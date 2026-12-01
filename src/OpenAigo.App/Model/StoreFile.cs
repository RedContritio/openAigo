// StoreFile —— 主题 store 的原子、查冲突、读写同步的持久化。
//
// 这个 store 跟官方客户端共用（同一个 AppData 文件），所以：
//
//   * 读与写共用同一跨进程命名 Mutex，读盘遇到短暂共享锁冲突时自动退避重试；
//   * 写绝不能是截断式覆盖：新文本先写进临时文件、刷盘，再用 File.Replace 换进去，
//     顺便留一份备份；
//   * 读失败的 Snapshot（Error != null）除非强制覆写，否则绝不允许 Write 盖掉原文件。

using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

using OpenAigo.Core;

namespace OpenAigo.App
{
    public static class StoreFile
    {
        /// <summary>读到的东西，以及用来发现并发改动所需的身份信息。</summary>
        public sealed class Snapshot
        {
            public string Path;
            public Dictionary<string, object> Data;
            public string Hash;      // 文件本来还不存在时是 null
            public string Error;     // 读失败时非 null，此时 Data 也是 null
            public bool RecoveredFromBackup;
        }

        private static string MutexNameFor(string path)
        {
            return "Local\\OpenAigoStore_" + HashOf(Encoding.UTF8.GetBytes(
                Path.GetFullPath(path).ToUpperInvariant())).Replace("-", "").Substring(0, 16);
        }

        /// <summary>读并解析 store。主文件损坏时自动回退尝试 .bak 备份；全失败时 <see cref="Snapshot.Data"/> 为 null。</summary>
        public static Snapshot Read(string path)
        {
            Snapshot snap = new Snapshot();
            snap.Path = path;
            if (string.IsNullOrEmpty(path))
            {
                snap.Error = "store.json 路径为空";
                return snap;
            }
            string mutexName = MutexNameFor(path);
            using (Mutex mutex = new Mutex(false, mutexName))
            {
                bool acquired = false;
                try
                {
                    try { acquired = mutex.WaitOne(5000); }
                    catch (AbandonedMutexException) { acquired = true; }
                    if (!acquired)
                    {
                        snap.Error = "store.json 读取锁超时";
                        return snap;
                    }

                    if (!File.Exists(path)) return snap;      // 还没有 store：Hash 保持 null
                    byte[] raw = ReadBytesWithRetry(path);
                    snap.Hash = HashOf(raw);
                    Exception primaryError = null;
                    try
                    {
                        string text = Encoding.UTF8.GetString(raw);
                        snap.Data = Json.Parse(text) as Dictionary<string, object>;
                        if (snap.Data == null) primaryError = new InvalidDataException("store.json 顶层不是对象");
                    }
                    catch (Exception ex)
                    {
                        primaryError = ex;
                    }

                    if (snap.Data == null)
                    {
                        // 主文件损坏/截断时尝试从同目录 .bak 备份恢复，保留主文件当前 Hash 以便用户保存覆盖修复。
                        string bak = path + ".bak";
                        if (File.Exists(bak))
                        {
                            try
                            {
                                byte[] bakRaw = ReadBytesWithRetry(bak);
                                Dictionary<string, object> bakData =
                                    Json.Parse(Encoding.UTF8.GetString(bakRaw)) as Dictionary<string, object>;
                                if (bakData != null)
                                {
                                    snap.Data = bakData;
                                    snap.RecoveredFromBackup = true;
                                    snap.Error = null;
                                    return snap;
                                }
                            }
                            catch (Exception) { }
                        }
                        snap.Error = primaryError != null ? primaryError.Message : "store.json 解析失败";
                    }
                }
                catch (Exception e)
                {
                    snap.Error = e.Message;
                }
                finally
                {
                    if (acquired)
                    {
                        try { mutex.ReleaseMutex(); } catch (Exception) { }
                    }
                }
            }
            return snap;
        }

        private static byte[] ReadBytesWithRetry(string path)
        {
            const int MaxAttempts = 5;
            for (int attempt = 0; attempt < MaxAttempts; attempt++)
            {
                try
                {
                    using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read,
                        FileShare.ReadWrite | FileShare.Delete))
                    using (MemoryStream ms = new MemoryStream())
                    {
                        fs.CopyTo(ms);
                        return ms.ToArray();
                    }
                }
                catch (IOException) when (attempt + 1 < MaxAttempts)
                {
                    Thread.Sleep(40 * (attempt + 1));
                }
            }
            throw new IOException("无法读取文件（持续被占用）：" + path);
        }

        /// <summary>
        /// 把 <paramref name="data"/> 写回 <paramref name="snap"/> 的路径。
        ///
        /// 如果读完之后别的写者改过这个文件，或者读盘本身失败，就在不碰文件的情况下返回 false，
        /// 除非带了 <paramref name="force"/>。写本身是临时文件 + 原子替换。
        /// </summary>
        public static bool Write(Snapshot snap, Dictionary<string, object> data, bool force, out string error)
        {
            error = null;
            if (snap == null || string.IsNullOrEmpty(snap.Path))
            {
                error = "store.json 快照无效";
                return false;
            }
            if (!force && snap.Error != null)
            {
                error = "store.json 读取失败，已拒绝覆写：" + snap.Error;
                return false;
            }
            string text = JsonOut.Write(data);
            string tmp = snap.Path + "." + System.Diagnostics.Process.GetCurrentProcess().Id
                + "." + Guid.NewGuid().ToString("N") + ".tmp";
            string mutexName = MutexNameFor(snap.Path);
            using (Mutex mutex = new Mutex(false, mutexName))
            {
                bool acquired = false;
                try
                {
                    try { acquired = mutex.WaitOne(5000); }
                    catch (AbandonedMutexException) { acquired = true; }
                    if (!acquired)
                    {
                        error = "store.json 写入锁超时";
                        return false;
                    }

                    if (!force)
                    {
                        string current = File.Exists(snap.Path) ? HashOf(ReadBytesWithRetry(snap.Path)) : null;
                        if (current != snap.Hash)
                        {
                            error = "store.json 已被其它程序修改";
                            return false;
                        }
                    }

                    string dir = Path.GetDirectoryName(snap.Path);
                    if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                    using (FileStream fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
                    using (StreamWriter w = new StreamWriter(fs, new UTF8Encoding(false)))
                    {
                        w.Write(text);
                        w.Flush();
                        fs.Flush(true);                 // 换文件之前这些字节得真的落到盘上
                    }

                    const int MaxReplaceAttempts = 5;
                    for (int attempt = 0; attempt < MaxReplaceAttempts; attempt++)
                    {
                        try
                        {
                            if (File.Exists(snap.Path))
                            {
                                // 原子换入；File.Replace 还会把上一版留成备份。
                                File.Replace(tmp, snap.Path, snap.Path + ".bak", true);
                            }
                            else
                            {
                                File.Move(tmp, snap.Path);
                            }
                            break;
                        }
                        catch (IOException) when (attempt + 1 < MaxReplaceAttempts)
                        {
                            Thread.Sleep(35 * (attempt + 1));
                        }
                    }

                    snap.Hash = HashOf(Encoding.UTF8.GetBytes(text));
                    snap.Error = null;
                    return true;
                }
                catch (Exception e)
                {
                    error = e.Message;
                    try { if (File.Exists(tmp)) File.Delete(tmp); } catch (Exception) { }
                    return false;
                }
                finally
                {
                    if (acquired)
                    {
                        try { mutex.ReleaseMutex(); } catch (Exception) { }
                    }
                }
            }
        }

        private static string HashOf(byte[] bytes)
        {
            using (SHA256 sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(bytes));
        }
    }
}
