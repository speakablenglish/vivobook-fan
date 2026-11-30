using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace VivobookFan
{
    internal sealed class FanAirflowView : Control
    {
        private static readonly Color Canvas = Color.FromArgb(16, 26, 42);
        private const float ReferenceRpm = 8400;
        private static readonly FanPosition LeftFan = new(0.266f, 0.645f, 0.054f, 0.041f, -2, 0.116f, 0.604f);
        private static readonly FanPosition RightFan = new(0.636f, 0.585f, 0.053f, 0.040f, 10, 0.686f, 0.507f);
        private readonly Bitmap laptop;
        private readonly Timer timer;
        private readonly FanVisual left;
        private readonly FanVisual right;
        private readonly GraphicsPath blade = CreateBlade();
        private readonly SolidBrush housing = new(Color.FromArgb(133, 13, 21, 33));
        private Bitmap backdrop;
        private int backdropDpi;
        private long frameTime;
        private bool rightToLeftLabels;
        private bool animationsEnabled = true;

        private readonly record struct FanPosition(float X, float Y, float RadiusX, float RadiusY,
            float Tilt, float OutletX, float OutletY);

        internal FanAirflowView(Color leftColor, Color rightColor)
        {
            left = new FanVisual(leftColor, -1);
            right = new FanVisual(rightColor, 1);
            BackColor = Canvas;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            using var asset = typeof(FanAirflowView).Assembly.GetManifestResourceStream("VivobookFan.Laptop");
            if (asset != null)
            {
                using var image = Image.FromStream(asset);
                laptop = new Bitmap(image);
            }
            timer = new Timer { Interval = 33 };
            timer.Tick += Animate;
            VisibleChanged += delegate { UpdateAnimation(); };
        }

        internal void SetFanNames(string leftName, string rightName, bool rightToLeft)
        {
            left.Name = leftName;
            right.Name = rightName;
            rightToLeftLabels = rightToLeft;
            AccessibleName = leftName + " / " + rightName;
            Invalidate();
        }

        public override Size GetPreferredSize(Size proposedSize) =>
            new Size(0, (int)Math.Round(282 * DeviceDpi / 96.0));

        internal void SetSpeeds(int leftRpm, int rightRpm)
        {
            if (left.Rpm == leftRpm && right.Rpm == rightRpm)
                return;
            left.SetRpm(leftRpm);
            right.SetRpm(rightRpm);
            UpdateAnimation();
            Invalidate();
        }

        internal void SetAnimations(bool enabled)
        {
            animationsEnabled = enabled;
            UpdateAnimation();
            Invalidate();
        }

        private void UpdateAnimation()
        {
            if (IsDisposed || Disposing)
                return;
            bool animate = animationsEnabled && Visible && (left.Rpm > 0 || right.Rpm > 0);
            if (timer.Enabled != animate)
            {
                frameTime = Stopwatch.GetTimestamp();
                timer.Enabled = animate;
            }
        }

        private void Animate(object sender, EventArgs args)
        {
            long now = Stopwatch.GetTimestamp();
            float elapsed = Math.Min(0.08f, (float)Stopwatch.GetElapsedTime(frameTime, now).TotalSeconds);
            frameTime = now;
            if (FindForm()?.WindowState == FormWindowState.Minimized)
                return;
            left.Advance(elapsed);
            right.Advance(elapsed);
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (Width < 2 || Height < 2)
                return;
            float dpi = DeviceDpi / 96f;
            float width = Width / dpi;
            float height = Height / dpi;
            RectangleF device = DeviceBounds(width, height);
            if (backdrop?.Size != ClientSize || backdropDpi != DeviceDpi)
                PrepareBackdrop(device, dpi);
            e.Graphics.DrawImageUnscaled(backdrop, 0, 0);

            var state = e.Graphics.Save();
            e.Graphics.ScaleTransform(dpi, dpi);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            PaintFan(e.Graphics, device, width, left, LeftFan);
            PaintFan(e.Graphics, device, width, right, RightFan);
            e.Graphics.Restore(state);

            int labelY = (int)Math.Round((device.Bottom + 4) * dpi);
            int leftCenter = (int)Math.Round((device.Left + device.Width * LeftFan.X) * dpi);
            int rightCenter = (int)Math.Round((device.Left + device.Width * RightFan.X) * dpi);
            int split = (leftCenter + rightCenter) / 2;
            DrawName(e.Graphics, left, LabelBounds(leftCenter, 0, split, labelY, dpi));
            DrawName(e.Graphics, right, LabelBounds(rightCenter, split, Width, labelY, dpi));
        }

        private RectangleF DeviceBounds(float width, float height)
        {
            float availableWidth = Math.Max(1, width - 30);
            float availableHeight = Math.Max(1, height - 44);
            float aspect = laptop == null ? 1.5f : laptop.Width / (float)laptop.Height;
            float deviceWidth = Math.Min(availableWidth, availableHeight * aspect);
            float deviceHeight = deviceWidth / aspect;
            float y = 10 + (availableHeight - deviceHeight) / 2;
            return new RectangleF((width - deviceWidth) / 2, y, deviceWidth, deviceHeight);
        }

        private void PrepareBackdrop(RectangleF device, float dpi)
        {
            backdrop?.Dispose();
            backdrop = new Bitmap(Width, Height);
            backdropDpi = DeviceDpi;
            using var graphics = Graphics.FromImage(backdrop);
            graphics.ScaleTransform(dpi, dpi);
            graphics.Clear(Canvas);
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;

            var bounds = new RectangleF(0, 0, Width / dpi, Height / dpi);
            using var gradient = new LinearGradientBrush(bounds, Color.FromArgb(25, 40, 61),
                Color.FromArgb(11, 19, 33), LinearGradientMode.Vertical);
            graphics.FillRectangle(gradient, bounds);
            using var gridDot = new SolidBrush(Color.FromArgb(46, 113, 152, 180));
            for (float y = 14; y < bounds.Height - 8; y += 15)
                for (float x = 14; x < bounds.Width - 8; x += 15)
                    graphics.FillEllipse(gridDot, x, y, 1.25f, 1.25f);
            using var frame = new Pen(Color.FromArgb(47, 67, 90));
            graphics.DrawRectangle(frame, 0.5f, 0.5f, bounds.Width - 1, bounds.Height - 1);
            if (laptop != null)
                graphics.DrawImage(laptop, device);
        }

        private static Rectangle LabelBounds(int center, int from, int to, int top, float dpi)
        {
            int width = Math.Min(to - from, (int)Math.Round(166 * dpi));
            return new Rectangle(Math.Clamp(center - width / 2, from, to - width), top, width, (int)Math.Round(22 * dpi));
        }

        private void PaintFan(Graphics graphics, RectangleF device, float width, FanVisual fan, FanPosition position)
        {
            if (fan.Rpm > 0)
            {
                float outletX = device.Left + device.Width * position.OutletX;
                PaintAirflow(graphics, outletX, device.Top + device.Height * position.OutletY, width, fan);
            }
            PaintRotor(graphics, device.Left + device.Width * position.X, device.Top + device.Height * position.Y,
                device.Width * position.RadiusX, device.Height * position.RadiusY, position.Tilt, fan);
        }

        private static void PaintAirflow(Graphics graphics, float x, float y, float width, FanVisual fan)
        {
            Color color = fan.Color;
            float available = fan.Direction < 0 ? x - 9 : width - x - 9;
            float reach = Math.Clamp(available, 1, 50 + fan.Intensity * 26);
            float rise = 20 + fan.Intensity * 17;
            for (int lane = -1; lane <= 1; lane++)
            {
                PointF PointAt(float progress) => new(
                    x + fan.Direction * reach * progress,
                    y + lane * (4 + 6 * progress) - rise * progress * progress);
                graphics.DrawBezier(fan.Guide, PointAt(0), PointAt(1f / 3), PointAt(2f / 3), PointAt(1));
                for (int pulse = 0; pulse < 2; pulse++)
                {
                    float position = (fan.Flow + pulse * 0.49f + (lane + 1) * 0.15f) % 1;
                    for (int segment = 0; segment < 5; segment++)
                    {
                        float start = position - 0.21f + segment * 0.041f;
                        if (start < 0 || start >= 1)
                            continue;
                        float intensity = (segment + 1) / 5f * MathF.Sin(MathF.PI * start);
                        fan.Light.Color = Color.FromArgb((int)(intensity * (130 + 110 * fan.Intensity)), color);
                        fan.Glow.Color = Color.FromArgb((int)(intensity * 35), color);
                        PointF from = PointAt(start);
                        PointF to = PointAt(Math.Min(1, start + 0.046f));
                        graphics.DrawLine(fan.Glow, from, to);
                        graphics.DrawLine(fan.Light, from, to);
                    }
                }
            }
        }

        private void PaintRotor(Graphics graphics, float x, float y, float radiusX, float radiusY, float tilt, FanVisual fan)
        {
            var state = graphics.Save();
            graphics.TranslateTransform(x, y);
            graphics.RotateTransform(tilt);
            graphics.ScaleTransform(radiusX, radiusY);
            graphics.FillEllipse(housing, -1, -1, 2, 2);
            graphics.DrawEllipse(fan.Ring, -1, -1, 2, 2);
            graphics.RotateTransform(fan.Angle);
            const int blades = 9;
            for (int index = 0; index < blades; index++)
            {
                graphics.FillPath(fan.Fill, blade);
                graphics.RotateTransform(360f / blades);
            }
            graphics.FillEllipse(fan.Hub, -0.17f, -0.17f, 0.34f, 0.34f);
            graphics.Restore(state);
        }

        private static GraphicsPath CreateBlade()
        {
            var blade = new GraphicsPath();
            blade.AddBezier(0.18f, 0, 0.31f, -0.28f, 0.40f, -0.58f, 0.75f, -0.49f);
            blade.AddBezier(0.75f, -0.49f, 0.90f, -0.46f, 0.95f, -0.28f, 0.86f, -0.20f);
            blade.AddBezier(0.86f, -0.20f, 0.68f, -0.21f, 0.41f, -0.11f, 0.18f, 0);
            blade.CloseFigure();
            return blade;
        }

        private void DrawName(Graphics graphics, FanVisual fan, Rectangle bounds)
        {
            var flags = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine |
                TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis;
            if (rightToLeftLabels)
                flags |= TextFormatFlags.RightToLeft;
            TextRenderer.DrawText(graphics, fan.Name, Font, bounds, fan.Color, flags);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                timer.Dispose();
                backdrop?.Dispose();
                laptop?.Dispose();
                blade.Dispose();
                housing.Dispose();
                left.Dispose();
                right.Dispose();
            }
            base.Dispose(disposing);
        }

        private sealed class FanVisual : IDisposable
        {
            private static readonly Color NoReading = Color.FromArgb(111, 128, 148);
            private static readonly Color BladeShade = Color.FromArgb(156, 53, 86, 108);
            internal readonly Color Color;
            internal readonly int Direction;
            internal readonly Pen Guide = new(Color.Transparent, 0.9f);
            internal readonly Pen Light = new(Color.Transparent) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            internal readonly Pen Glow = new(Color.Transparent) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            internal readonly Pen Ring = new(Color.Transparent, 0.032f);
            internal readonly SolidBrush Hub = new(NoReading);
            internal readonly LinearGradientBrush Fill = new(new RectangleF(0, -0.60f, 1, 0.7f),
                NoReading, BladeShade, LinearGradientMode.Vertical);
            internal string Name = "";
            internal int Rpm = -1;
            internal float Angle;
            internal float Flow;
            internal float Intensity => Math.Clamp(Rpm / ReferenceRpm, 0, 1);

            internal FanVisual(Color color, int direction)
            {
                Color = color;
                Direction = direction;
                SetRpm(-1);
            }

            internal void SetRpm(int rpm)
            {
                Rpm = rpm;
                Color display = rpm >= 0 ? Color : NoReading;
                Ring.Color = Color.FromArgb(124, display);
                Hub.Color = display;
                Fill.LinearColors = new[] { Color.FromArgb(rpm > 0 ? 210 : 108, display), BladeShade };
                Guide.Color = Color.FromArgb(17 + (int)(26 * Intensity), Color);
                Light.Width = 1.3f + Intensity;
                Glow.Width = 5 + 3 * Intensity;
            }

            public void Dispose()
            {
                Guide.Dispose();
                Light.Dispose();
                Glow.Dispose();
                Ring.Dispose();
                Hub.Dispose();
                Fill.Dispose();
            }

            internal void Advance(float elapsed)
            {
                if (Rpm <= 0)
                    return;
                Angle = (Angle + Direction * (45 + 520 * Intensity) * elapsed) % 360;
                Flow = (Flow + (0.24f + 1.25f * Intensity) * elapsed) % 1;
            }
        }
    }
}
