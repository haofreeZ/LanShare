using System;
using System.Drawing;
using System.Drawing.Drawing2D;

namespace LanShare
{
    /// <summary>
    /// 运行时画的设备小图标，避免依赖图标字体或外部资源。
    /// </summary>
    public static class Icons
    {
        static Image _phone;
        static Image _pc;
        static Image _unknown;

        public static Image Phone
        {
            get
            {
                if (_phone == null) _phone = MakePhone();
                return _phone;
            }
        }

        public static Image Pc
        {
            get
            {
                if (_pc == null) _pc = MakePc();
                return _pc;
            }
        }

        public static Image Unknown
        {
            get
            {
                if (_unknown == null) _unknown = MakeUnknown();
                return _unknown;
            }
        }

        public static Image For(string platform)
        {
            if (string.Equals(platform, "android", StringComparison.OrdinalIgnoreCase)) return Phone;
            if (string.Equals(platform, "unknown", StringComparison.OrdinalIgnoreCase)) return Unknown;
            return Pc;
        }

        static Bitmap MakePhone()
        {
            var bmp = new Bitmap(18, 18);
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);
                var color = Color.FromArgb(96, 104, 118);
                using (var pen = new Pen(color, 1.4f))
                {
                    var body = new Rectangle(5, 2, 8, 14);
                    using (var path = RoundRect(body, 2))
                        g.DrawPath(pen, path);
                    g.DrawLine(pen, 8, 13, 10, 13);
                }
            }
            return bmp;
        }

        static Bitmap MakePc()
        {
            var bmp = new Bitmap(18, 18);
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);
                var color = Color.FromArgb(96, 104, 118);
                using (var pen = new Pen(color, 1.4f))
                {
                    using (var path = RoundRect(new Rectangle(2, 3, 14, 10), 2))
                        g.DrawPath(pen, path);
                    g.DrawLine(pen, 9, 13, 9, 15);
                    g.DrawLine(pen, 6, 15, 12, 15);
                }
            }
            return bmp;
        }

        static Bitmap MakeUnknown()
        {
            var bmp = new Bitmap(18, 18);
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAlias;
                g.Clear(Color.Transparent);
                var color = Color.FromArgb(150, 157, 168);
                using (var pen = new Pen(color, 1.3f))
                    g.DrawEllipse(pen, 2.5f, 2.5f, 13f, 13f);
                using (var font = new Font("Microsoft YaHei UI", 8.5f, FontStyle.Bold))
                using (var brush = new SolidBrush(color))
                using (var format = new StringFormat())
                {
                    format.Alignment = StringAlignment.Center;
                    format.LineAlignment = StringAlignment.Center;
                    g.DrawString("?", font, brush, new RectangleF(0, 0, 18, 18), format);
                }
            }
            return bmp;
        }

        static GraphicsPath RoundRect(Rectangle r, int radius)
        {
            int d = radius * 2;
            var path = new GraphicsPath();
            path.AddArc(r.X, r.Y, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }
    }
}
