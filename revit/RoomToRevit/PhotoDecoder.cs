// Reads the headset's JPEG photos and writes the texture image, using Windows' built-in imaging.
using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;

namespace RoomToRevit
{
    public static class PhotoDecoder
    {
        /// <summary>
        /// Decodes a JPEG into RGB with row 0 = bottom. The headset's tiny thumbnail (same layout)
        /// tells us which way up the JPEG was written, so the photo can't end up upside down.
        /// </summary>
        public static (int w, int h, byte[] rgb) Decode(byte[] jpeg, byte[] thumb)
        {
            using var ms = new MemoryStream(jpeg);
            using var bmp = new Bitmap(ms);
            int w = bmp.Width, h = bmp.Height;
            var data = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
            var rgb = new byte[w * h * 3];
            try
            {
                var row = new byte[Math.Abs(data.Stride)];
                for (int y = 0; y < h; y++)
                {
                    Marshal.Copy(data.Scan0 + y * data.Stride, row, 0, row.Length);
                    int dst = (h - 1 - y) * w * 3; // image top row -> last row (row 0 = bottom)
                    for (int x = 0; x < w; x++)
                    {
                        rgb[dst + 3 * x] = row[3 * x + 2];     // Windows stores B, G, R
                        rgb[dst + 3 * x + 1] = row[3 * x + 1];
                        rgb[dst + 3 * x + 2] = row[3 * x];
                    }
                }
            }
            finally { bmp.UnlockBits(data); }

            if (thumb != null && thumb.Length == Keyframe.ThumbW * Keyframe.ThumbH * 3 &&
                ThumbDiff(rgb, w, h, thumb, false) > ThumbDiff(rgb, w, h, thumb, true))
                FlipRows(rgb, w, h);
            return (w, h, rgb);
        }

        private static long ThumbDiff(byte[] rgb, int w, int h, byte[] thumb, bool flipped)
        {
            int tw = Keyframe.ThumbW, th = Keyframe.ThumbH;
            long diff = 0;
            for (int ty = 0; ty < th; ty++)
            for (int tx = 0; tx < tw; tx++)
            {
                // centre pixel of the thumbnail cell
                int x = (tx * w + w / 2) / tw;
                int y = (ty * h + h / 2) / th;
                if (flipped) y = h - 1 - y;
                for (int c = 0; c < 3; c++)
                    diff += Math.Abs(rgb[(y * w + x) * 3 + c] - thumb[(ty * tw + tx) * 3 + c]);
            }
            return diff;
        }

        private static void FlipRows(byte[] rgb, int w, int h)
        {
            int stride = w * 3;
            var tmp = new byte[stride];
            for (int y = 0; y < h / 2; y++)
            {
                Buffer.BlockCopy(rgb, y * stride, tmp, 0, stride);
                Buffer.BlockCopy(rgb, (h - 1 - y) * stride, rgb, y * stride, stride);
                Buffer.BlockCopy(tmp, 0, rgb, (h - 1 - y) * stride, stride);
            }
        }

        /// <summary>Saves an RGB image (row 0 = bottom) as a JPEG file the right way up.</summary>
        public static void SaveJpeg(string path, byte[] rgb, int w, int h, long quality = 90)
        {
            using var bmp = new Bitmap(w, h, PixelFormat.Format24bppRgb);
            var data = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format24bppRgb);
            try
            {
                var row = new byte[Math.Abs(data.Stride)];
                for (int y = 0; y < h; y++)
                {
                    int src = (h - 1 - y) * w * 3;
                    for (int x = 0; x < w; x++)
                    {
                        row[3 * x] = rgb[src + 3 * x + 2];
                        row[3 * x + 1] = rgb[src + 3 * x + 1];
                        row[3 * x + 2] = rgb[src + 3 * x];
                    }
                    Marshal.Copy(row, 0, data.Scan0 + y * data.Stride, row.Length);
                }
            }
            finally { bmp.UnlockBits(data); }

            var codec = Array.Find(ImageCodecInfo.GetImageEncoders(), c => c.FormatID == ImageFormat.Jpeg.Guid);
            using var p = new EncoderParameters(1);
            p.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, quality);
            bmp.Save(path, codec, p);
        }
    }
}
