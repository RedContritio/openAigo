// Crop.Export —— 把选中的矩形变成一个文件。
// 图片裁剪在这里裁完再缩放；视频裁剪走一趟 ffmpeg，因为平时是设备在服务端做裁剪。

using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows.Media.Imaging;

using OpenAigo.Core;
using OpenAigo.Hardware;
using OpenAigo.Render;
using OpenAigo.Transport;

namespace OpenAigo.App
{
    public sealed partial class Crop
    {
        /// <summary>
        /// 用显式的素材像素矩形裁一次。对话框那条路走 Confirm()；这个存在的意义是
        /// 可以不动鼠标就把结果验出来。
        /// </summary>
        public string ProduceRect(int x, int y, int w, int h)
        {
            return _video ? CropVideo(x, y, w, h) : CropImage(x, y, w, h);
        }

        private void Confirm()
        {
            try
            {
                double scale = _imgW <= 0 ? 1 : ((BitmapSource)_photo.Source).PixelWidth / _imgW;
                int x = (int)Math.Round((_box.X - _imgLeft) * scale);
                int y = (int)Math.Round((_box.Y - _imgTop) * scale);
                int w = (int)Math.Round(_box.Width * scale);
                int h = (int)Math.Round(_box.Height * scale);
                if (_video) ResultPath = CropVideo(x, y, w, h);
                else ResultPath = CropImage(x, y, w, h);
                Window.Close();
            }
            catch (Exception e)
            {
                Ui.Message(Window, Lang.T("theme.tips"), Lang.T("裁剪失败：\n") + e.Message);
            }
        }

        /// <summary>图片路径：先裁源图，再缩放画进屏幕尺寸。</summary>
        private string CropImage(int x, int y, int w, int h)
        {
            using (System.Drawing.Bitmap src = new System.Drawing.Bitmap(_source))
            {
                if (w <= 0) w = 1;
                if (h <= 0) h = 1;
                using (System.Drawing.Bitmap dst = new System.Drawing.Bitmap(_screenW, _screenH))
                using (System.Drawing.Graphics g = System.Drawing.Graphics.FromImage(dst))
                {
                    // 框可能有一部分落在图外面；那些像素留黑，Cropper.js 的遮罩也是这个效果。
                    g.Clear(System.Drawing.Color.Black);
                    g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                    g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
                    g.DrawImage(src, new System.Drawing.Rectangle(0, 0, _screenW, _screenH),
                        new System.Drawing.Rectangle(x, y, w, h), System.Drawing.GraphicsUnit.Pixel);
                    string temp = Path.Combine(Path.GetTempPath(), "aigo-crop-"
                        + DateTime.Now.Ticks.ToString(CultureInfo.InvariantCulture) + ".png");
                    dst.Save(temp, System.Drawing.Imaging.ImageFormat.Png);
                    return temp;
                }
            }
        }

        /// <summary>
        /// 视频路径：官方客户端把矩形发给设备（mediaVideoCropAdd），自己从不解码文件。
        /// 没有设备时等价做法就是跑一趟 ffmpeg，它顺手把宽高压成偶数——H.264 不收奇数，
        /// 官方那边也是向下取整的。
        /// </summary>
        /// <summary>把视频裁剪矩形安全钳制在源视频边界内并向下取偶数，避免右/下贴边触发 ffmpeg exit code 1。</summary>
        public static void ClampVideoCropRect(int srcW, int srcH, ref int x, ref int y, ref int w, ref int h)
        {
            if (x < 0) { w += x; x = 0; }
            if (y < 0) { h += y; y = 0; }
            if (srcW > 0)
            {
                if (x >= srcW) { w = 0; }
                else if (x + w > srcW) { w = srcW - x; }
            }
            if (srcH > 0)
            {
                if (y >= srcH) { h = 0; }
                else if (y + h > srcH) { h = srcH - y; }
            }
            if (w % 2 != 0) w--;
            if (h % 2 != 0) h--;
        }

        private string CropVideo(int x, int y, int w, int h)
        {
            string ffmpeg = MediaLib.Ffmpeg();
            if (ffmpeg == null) throw new InvalidOperationException(Lang.T("需要 ffmpeg 才能裁剪视频"));
            int srcW = 0, srcH = 0;
            BitmapSource previewSrc = _photo != null ? _photo.Source as BitmapSource : null;
            if (previewSrc != null) { srcW = previewSrc.PixelWidth; srcH = previewSrc.PixelHeight; }
            ClampVideoCropRect(srcW, srcH, ref x, ref y, ref w, ref h);
            if (w <= 0 || h <= 0) throw new InvalidOperationException(Lang.T("选区和素材没有交集"));

            string temp = Path.Combine(Path.GetTempPath(), "aigo-crop-"
                + DateTime.Now.Ticks.ToString(CultureInfo.InvariantCulture) + ".mp4");
            ProcessStartInfo psi = new ProcessStartInfo(ffmpeg);
            psi.ArgumentList.Add("-y");
            psi.ArgumentList.Add("-loglevel");
            psi.ArgumentList.Add("error");
            psi.ArgumentList.Add("-i");
            psi.ArgumentList.Add(_source);
            psi.ArgumentList.Add("-vf");
            psi.ArgumentList.Add(string.Format(CultureInfo.InvariantCulture,
                "crop={0}:{1}:{2}:{3},scale={4}:{5}", w, h, x, y, _screenW, _screenH));
            psi.ArgumentList.Add("-c:v");
            psi.ArgumentList.Add("libx264");
            psi.ArgumentList.Add("-pix_fmt");
            psi.ArgumentList.Add("yuv420p");
            psi.ArgumentList.Add("-an");
            psi.ArgumentList.Add(temp);
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            using (Process p = Process.Start(psi))
            {
                if (p == null) throw new InvalidOperationException(Lang.T("ffmpeg 启动失败"));
                if (!p.WaitForExit(120000))
                {
                    try { p.Kill(); } catch (Exception) { }
                    try { if (File.Exists(temp)) File.Delete(temp); } catch (Exception) { }
                    throw new InvalidOperationException(Lang.T("ffmpeg 裁剪超时"));
                }
                if (p.ExitCode != 0)
                {
                    try { if (File.Exists(temp)) File.Delete(temp); } catch (Exception) { }
                    throw new InvalidOperationException(Lang.T("ffmpeg 裁剪失败（退出码 " + p.ExitCode + "）"));
                }
            }
            if (!File.Exists(temp)) throw new InvalidOperationException(Lang.T("ffmpeg 没有产出文件"));
            return temp;
        }
    }
}
