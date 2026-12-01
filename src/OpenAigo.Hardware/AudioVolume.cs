// 系统主音量读取：通过 Windows CoreAudio COM（IMMDeviceEnumerator → IAudioEndpointVolume）
// 读取默认播放设备的实时主音量（0..100，静音时返回 0），对应官方 loudness 模块。

using System;
using System.Runtime.InteropServices;

namespace OpenAigo.Hardware
{
    public static class AudioVolume
    {
        private static readonly Guid ClsidMMDeviceEnumerator = new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E");
        private static Guid IidIAudioEndpointVolume = new Guid("5CDF2C82-841E-4546-9722-0CF74078229A");

        private const int ERender = 0;
        private const int EMultimedia = 1;
        private const int ClsCtxAll = 23;

        /// <summary>读取当前默认播放设备的主音量百分比（0..100）；无音频设备时返回 false。</summary>
        public static bool TryRead(out double percent)
        {
            percent = double.NaN;
            IMMDeviceEnumerator enumerator = null;
            IMMDevice device = null;
            object rawEndpoint = null;
            IAudioEndpointVolume endpoint = null;
            try
            {
                Type t = Type.GetTypeFromCLSID(ClsidMMDeviceEnumerator);
                if (t == null) return false;
                enumerator = (IMMDeviceEnumerator)Activator.CreateInstance(t);
                if (enumerator == null) return false;

                if (enumerator.GetDefaultAudioEndpoint(ERender, EMultimedia, out device) != 0 || device == null)
                    return false;

                Guid iid = IidIAudioEndpointVolume;
                if (device.Activate(ref iid, ClsCtxAll, IntPtr.Zero, out rawEndpoint) != 0 || rawEndpoint == null)
                    return false;
                endpoint = rawEndpoint as IAudioEndpointVolume;
                if (endpoint == null) return false;

                bool muted;
                if (endpoint.GetMute(out muted) == 0 && muted)
                {
                    percent = 0;
                    return true;
                }

                float scalar;
                if (endpoint.GetMasterVolumeLevelScalar(out scalar) != 0
                    || float.IsNaN(scalar) || float.IsInfinity(scalar))
                    return false;

                percent = Math.Max(0, Math.Min(100, Math.Round(scalar * 100.0)));
                return true;
            }
            catch (Exception)
            {
                return false;
            }
            finally
            {
                if (endpoint != null) try { Marshal.ReleaseComObject(endpoint); } catch { }
                else if (rawEndpoint != null) try { Marshal.ReleaseComObject(rawEndpoint); } catch { }
                if (device != null) try { Marshal.ReleaseComObject(device); } catch { }
                if (enumerator != null) try { Marshal.ReleaseComObject(enumerator); } catch { }
            }
        }

        [ComImport]
        [Guid("A95664D2-9614-4F35-A746-DE8DB63617E6")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDeviceEnumerator
        {
            [PreserveSig]
            int EnumAudioEndpoints(int dataFlow, int dwStateMask, out IntPtr ppDevices);

            [PreserveSig]
            int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice ppEndpoint);
        }

        [ComImport]
        [Guid("D666063F-1587-4E43-81F1-B948E807363F")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDevice
        {
            [PreserveSig]
            int Activate(ref Guid iid, int dwClsCtx, IntPtr pActivationParams,
                [MarshalAs(UnmanagedType.IUnknown)] out object ppInterface);
        }

        [ComImport]
        [Guid("5CDF2C82-841E-4546-9722-0CF74078229A")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioEndpointVolume
        {
            [PreserveSig] int RegisterControlChangeNotify(IntPtr pNotify);
            [PreserveSig] int UnregisterControlChangeNotify(IntPtr pNotify);
            [PreserveSig] int GetChannelCount(out uint pnChannelCount);
            [PreserveSig] int SetMasterVolumeLevel(float fLevelDB, ref Guid pguidEventContext);
            [PreserveSig] int SetMasterVolumeLevelScalar(float fLevel, ref Guid pguidEventContext);
            [PreserveSig] int GetMasterVolumeLevel(out float pfLevelDB);
            [PreserveSig] int GetMasterVolumeLevelScalar(out float pfLevel);
            [PreserveSig] int SetChannelVolumeLevel(uint nChannel, float fLevelDB, ref Guid pguidEventContext);
            [PreserveSig] int SetChannelVolumeLevelScalar(uint nChannel, float fLevel, ref Guid pguidEventContext);
            [PreserveSig] int GetChannelVolumeLevel(uint nChannel, out float pfLevelDB);
            [PreserveSig] int GetChannelVolumeLevelScalar(uint nChannel, out float pfLevel);
            [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool bMute, ref Guid pguidEventContext);
            [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool pbMute);
        }
    }
}
