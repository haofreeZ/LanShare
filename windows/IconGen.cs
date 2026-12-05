using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;

class IconGen
{
    static GraphicsPath RoundRect(int size, int rad)
    {
        var p = new GraphicsPath();
        int d = rad * 2;
        p.AddArc(0, 0, d, d, 180, 90);
        p.AddArc(size - 1 - d, 0, d, d, 270, 90);
        p.AddArc(size - 1 - d, size - 1 - d, d, d, 0, 90);
        p.AddArc(0, size - 1 - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    static Bitmap Render(int size)
    {
        var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);

            int rad = Math.Max(2, (int)Math.Round(size * 0.22));
            using (var path = RoundRect(size, rad))
            using (var brush = new SolidBrush(Color.FromArgb(45, 120, 235)))
                g.FillPath(brush, path);

            // 与安卓自适应图标同一套 108 坐标系，略微放大让小尺寸更清楚
            double s = size / 108.0;
            double k = 1.12;
            Func<double, float> X = x => (float)((54 + (x - 54) * k) * s);
            Func<double, float> Y = y => (float)((54 + (y - 54) * k) * s);

            using (var pen = new Pen(Color.White, (float)(6.0 * s * k)))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                pen.LineJoin = LineJoin.Round;

                g.DrawLine(pen, X(32), Y(42), X(72), Y(42));
                g.DrawLines(pen, new PointF[] {
                    new PointF(X(64), Y(34)),
                    new PointF(X(72), Y(42)),
                    new PointF(X(64), Y(50)) });

                g.DrawLine(pen, X(76), Y(66), X(36), Y(66));
                g.DrawLines(pen, new PointF[] {
                    new PointF(X(44), Y(58)),
                    new PointF(X(36), Y(66)),
                    new PointF(X(44), Y(74)) });
            }
        }
        return bmp;
    }

    static void Main(string[] args)
    {
        string outIco = args[0];
        string preview = args.Length > 1 ? args[1] : null;

        int[] sizes = new int[] { 16, 24, 32, 48, 64, 128, 256 };
        var pngs = new byte[sizes.Length][];
        for (int i = 0; i < sizes.Length; i++)
        {
            using (var bmp = Render(sizes[i]))
            using (var ms = new MemoryStream())
            {
                bmp.Save(ms, ImageFormat.Png);
                pngs[i] = ms.ToArray();
            }
        }

        using (var fs = new FileStream(outIco, FileMode.Create))
        using (var bw = new BinaryWriter(fs))
        {
            bw.Write((short)0);
            bw.Write((short)1);
            bw.Write((short)sizes.Length);

            int offset = 6 + 16 * sizes.Length;
            for (int i = 0; i < sizes.Length; i++)
            {
                bw.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i]));
                bw.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i]));
                bw.Write((byte)0);
                bw.Write((byte)0);
                bw.Write((short)1);
                bw.Write((short)32);
                bw.Write(pngs[i].Length);
                bw.Write(offset);
                offset += pngs[i].Length;
            }
            foreach (var png in pngs) bw.Write(png);
        }

        if (preview != null)
        {
            using (var bmp = Render(256)) bmp.Save(preview, ImageFormat.Png);
        }

        Console.WriteLine("ok " + new FileInfo(outIco).Length + " bytes");
    }
}
