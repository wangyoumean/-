using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace MouseDebounceV2
{
    /// <summary>统一配色与绘图辅助（浅色现代风格）。</summary>
    internal static class Theme
    {
        // 背景与卡片
        public static readonly Color WindowBack = Color.FromArgb(241, 244, 248);
        public static readonly Color CardBack = Color.White;
        public static readonly Color CardBorder = Color.FromArgb(229, 233, 240);

        // 文本
        public static readonly Color TextPrimary = Color.FromArgb(24, 32, 46);
        public static readonly Color TextSecondary = Color.FromArgb(101, 111, 126);
        public static readonly Color TextFaint = Color.FromArgb(148, 156, 169);

        // 主色与状态色
        public static readonly Color Accent = Color.FromArgb(59, 108, 245);
        public static readonly Color AccentDark = Color.FromArgb(44, 88, 216);
        public static readonly Color AccentLight = Color.FromArgb(232, 238, 253);
        public static readonly Color Danger = Color.FromArgb(226, 68, 68);
        public static readonly Color DangerDark = Color.FromArgb(198, 49, 49);
        public static readonly Color Success = Color.FromArgb(34, 179, 105);
        public static readonly Color SuccessDark = Color.FromArgb(26, 150, 87);
        public static readonly Color Warning = Color.FromArgb(240, 158, 44);
        public static readonly Color Neutral = Color.FromArgb(160, 168, 180);
        public static readonly Color TrackBack = Color.FromArgb(226, 231, 239);

        public static GraphicsPath RoundRect(RectangleF rect, float radius)
        {
            float d = radius * 2f;
            GraphicsPath path = new GraphicsPath();
            if (radius <= 0f || rect.Width <= 0f || rect.Height <= 0f)
            {
                path.AddRectangle(rect);
                return path;
            }
            d = Math.Min(d, Math.Min(rect.Width, rect.Height));
            path.AddArc(rect.X, rect.Y, d, d, 180, 90);
            path.AddArc(rect.Right - d, rect.Y, d, d, 270, 90);
            path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
            path.AddArc(rect.X, rect.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        public static Color Mix(Color a, Color b, float t)
        {
            if (t < 0f) t = 0f;
            if (t > 1f) t = 1f;
            return Color.FromArgb(
                (int)(a.R + (b.R - a.R) * t),
                (int)(a.G + (b.G - a.G) * t),
                (int)(a.B + (b.B - a.B) * t));
        }
    }

    /// <summary>
    /// 鼠标造型图标：俯视机身 + 滚轮，右下角状态圆点。
    /// Icon.FromHandle 不拥有句柄，释放时必须 DestroyIcon，否则泄漏 GDI 句柄。
    /// </summary>
    internal sealed class MouseIcon : IDisposable
    {
        public readonly Icon Icon;
        private IntPtr _handle;

        private MouseIcon(Icon icon, IntPtr handle)
        {
            Icon = icon;
            _handle = handle;
        }

        public static MouseIcon Create(Color statusColor)
        {
            IntPtr handle;
            using (Bitmap bmp = new Bitmap(32, 32))
            {
                using (Graphics g = Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.Clear(Color.Transparent);

                    using (GraphicsPath body = Theme.RoundRect(new RectangleF(8, 2, 15, 26), 7))
                    using (Brush bodyFill = new SolidBrush(Color.FromArgb(248, 249, 251)))
                    using (Pen outline = new Pen(Color.FromArgb(55, 65, 81), 1.6f))
                    {
                        g.FillPath(bodyFill, body);
                        g.DrawPath(outline, body);
                    }

                    using (Pen divider = new Pen(Color.FromArgb(55, 65, 81), 1.2f))
                    {
                        g.DrawLine(divider, 9, 11, 22, 11);
                    }

                    using (GraphicsPath wheel = Theme.RoundRect(new RectangleF(14, 4, 3, 5), 1))
                    using (Brush wheelFill = new SolidBrush(Color.FromArgb(55, 65, 81)))
                    {
                        g.FillPath(wheelFill, wheel);
                    }

                    using (Brush ring = new SolidBrush(Color.White))
                    {
                        g.FillEllipse(ring, 17, 19, 12, 12);
                    }
                    using (Pen ringPen = new Pen(Color.FromArgb(40, 0, 0, 0), 1f))
                    {
                        g.DrawEllipse(ringPen, 17, 19, 12, 12);
                    }
                    using (Brush dot = new SolidBrush(statusColor))
                    {
                        g.FillEllipse(dot, 19.5f, 21.5f, 7f, 7f);
                    }
                }
                handle = bmp.GetHicon();
            }
            return new MouseIcon(Icon.FromHandle(handle), handle);
        }

        public void Dispose()
        {
            if (_handle != IntPtr.Zero)
            {
                DestroyIcon(_handle);
                _handle = IntPtr.Zero;
            }
            Icon.Dispose();
        }

        [DllImport("user32.dll")]
        private static extern bool DestroyIcon(IntPtr handle);
    }

    /// <summary>圆角卡片容器，白底 + 细边框 + 淡投影。</summary>
    internal sealed class CardPanel : Panel
    {
        public int CornerRadius = 12;

        public CardPanel()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.UserPaint | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            RectangleF rect = new RectangleF(0.5f, 0.5f, Width - 2f, Height - 2f);
            // 淡投影：底部一条更深的圆角描边
            using (GraphicsPath shadow = Theme.RoundRect(
                new RectangleF(rect.X, rect.Y + 1.5f, rect.Width, rect.Height), CornerRadius))
            using (Pen shadowPen = new Pen(Color.FromArgb(18, 30, 46, 80), 2f))
            {
                g.DrawPath(shadowPen, shadow);
            }
            using (GraphicsPath path = Theme.RoundRect(rect, CornerRadius))
            {
                using (Brush fill = new SolidBrush(Theme.CardBack))
                {
                    g.FillPath(fill, path);
                }
                using (Pen border = new Pen(Theme.CardBorder, 1f))
                {
                    g.DrawPath(border, path);
                }
            }
            base.OnPaint(e);
        }
    }

    /// <summary>圆角按钮，支持主色/描边两种样式与悬停/按下反馈。</summary>
    internal sealed class ModernButton : Button
    {
        private bool _hovered;
        private bool _pressed;

        public Color BaseColor = Theme.Accent;
        public Color HoverColor = Theme.AccentDark;
        public bool Outline;
        public int CornerRadius = 10;

        public ModernButton()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.UserPaint | ControlStyles.SupportsTransparentBackColor, true);
            FlatStyle = FlatStyle.Flat;
            FlatAppearance.BorderSize = 0;
            BackColor = Color.Transparent;
            ForeColor = Color.White;
            Cursor = Cursors.Hand;
        }

        public void SetPalette(Color baseColor, Color hoverColor)
        {
            BaseColor = baseColor;
            HoverColor = hoverColor;
            Invalidate();
        }

        protected override void OnMouseEnter(EventArgs e) { _hovered = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hovered = false; _pressed = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { _pressed = true; Invalidate(); base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { _pressed = false; Invalidate(); base.OnMouseUp(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

            // 用父容器背景色打底，避免圆角外露出默认灰
            Color parentBack = Parent != null ? GetOpaqueParentColor() : Theme.WindowBack;
            g.Clear(parentBack);

            Color fill = BaseColor;
            if (_pressed) fill = Theme.Mix(HoverColor, Color.Black, 0.08f);
            else if (_hovered) fill = HoverColor;
            if (!Enabled) fill = Theme.Mix(BaseColor, Theme.WindowBack, 0.55f);

            RectangleF rect = new RectangleF(0.5f, 0.5f, Width - 2f, Height - 2f);
            using (GraphicsPath path = Theme.RoundRect(rect, CornerRadius))
            {
                if (Outline)
                {
                    using (Brush back = new SolidBrush(_hovered ? Theme.AccentLight : Theme.CardBack))
                    {
                        g.FillPath(back, path);
                    }
                    using (Pen pen = new Pen(fill, 1.4f))
                    {
                        g.DrawPath(pen, path);
                    }
                }
                else
                {
                    using (Brush brush = new SolidBrush(fill))
                    {
                        g.FillPath(brush, path);
                    }
                }
            }

            Color textColor = Outline ? fill : ForeColor;
            if (!Enabled) textColor = Outline ? Theme.TextFaint : Color.FromArgb(235, 238, 244);
            TextRenderer.DrawText(g, Text, Font, new Rectangle(0, 0, Width, Height), textColor,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }

        private Color GetOpaqueParentColor()
        {
            Control p = Parent;
            while (p != null)
            {
                if (p.BackColor.A == 255 && p.BackColor != Color.Transparent) return p.BackColor;
                p = p.Parent;
            }
            return Theme.WindowBack;
        }
    }

    /// <summary>iOS 风格开关。</summary>
    internal sealed class ToggleSwitch : Control
    {
        private bool _checked;
        private bool _hovered;

        public event EventHandler CheckedChanged;

        public ToggleSwitch()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.UserPaint | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
            Size = new Size(44, 24);
            Cursor = Cursors.Hand;
        }

        public bool Checked
        {
            get { return _checked; }
            set
            {
                if (_checked == value) return;
                _checked = value;
                Invalidate();
                EventHandler handler = CheckedChanged;
                if (handler != null) handler(this, EventArgs.Empty);
            }
        }

        /// <summary>仅更新显示，不触发 CheckedChanged（用于状态同步）。</summary>
        public void SetCheckedSilently(bool value)
        {
            if (_checked == value) return;
            _checked = value;
            Invalidate();
        }

        protected override void OnMouseEnter(EventArgs e) { _hovered = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hovered = false; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left && ClientRectangle.Contains(e.Location))
            {
                Checked = !Checked;
            }
            base.OnMouseUp(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            float h = Height - 2f;
            RectangleF track = new RectangleF(1f, 1f, Width - 2f, h);
            Color trackColor = _checked ? Theme.Accent : Theme.Neutral;
            if (_hovered) trackColor = Theme.Mix(trackColor, Color.Black, 0.07f);
            if (!Enabled) trackColor = Theme.Mix(trackColor, Theme.WindowBack, 0.5f);

            using (GraphicsPath path = Theme.RoundRect(track, h / 2f))
            using (Brush brush = new SolidBrush(trackColor))
            {
                g.FillPath(brush, path);
            }

            float knobD = h - 6f;
            float knobX = _checked ? Width - 4f - knobD : 4f;
            using (Brush knob = new SolidBrush(Color.White))
            {
                g.FillEllipse(knob, knobX, 4f, knobD, knobD);
            }
        }
    }

    /// <summary>扁平滑块：圆形拇指 + 已填充轨道，替代系统 TrackBar。</summary>
    internal sealed class ModernSlider : Control
    {
        private int _minimum = 0;
        private int _maximum = 100;
        private int _value = 50;
        private bool _dragging;
        private bool _hovered;

        public event EventHandler ValueChanged;

        public ModernSlider()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.UserPaint | ControlStyles.SupportsTransparentBackColor |
                ControlStyles.Selectable, true);
            BackColor = Color.Transparent;
            Size = new Size(200, 28);
            Cursor = Cursors.Hand;
            TabStop = true;
        }

        public int Minimum
        {
            get { return _minimum; }
            set { _minimum = value; if (_value < _minimum) _value = _minimum; Invalidate(); }
        }

        public int Maximum
        {
            get { return _maximum; }
            set { _maximum = value; if (_value > _maximum) _value = _maximum; Invalidate(); }
        }

        public int Value
        {
            get { return _value; }
            set
            {
                int clamped = Math.Max(_minimum, Math.Min(_maximum, value));
                if (clamped == _value) return;
                _value = clamped;
                Invalidate();
                EventHandler handler = ValueChanged;
                if (handler != null) handler(this, EventArgs.Empty);
            }
        }

        private const float ThumbDiameter = 18f;
        private const float TrackHeight = 6f;

        private float TrackLeft { get { return ThumbDiameter / 2f + 1f; } }
        private float TrackRight { get { return Width - ThumbDiameter / 2f - 1f; } }

        private float ValueToX(int value)
        {
            if (_maximum <= _minimum) return TrackLeft;
            float t = (value - _minimum) / (float)(_maximum - _minimum);
            return TrackLeft + t * (TrackRight - TrackLeft);
        }

        private int XToValue(float x)
        {
            float span = TrackRight - TrackLeft;
            if (span <= 0f) return _minimum;
            float t = (x - TrackLeft) / span;
            if (t < 0f) t = 0f;
            if (t > 1f) t = 1f;
            return _minimum + (int)Math.Round(t * (_maximum - _minimum));
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                Focus();
                _dragging = true;
                Value = XToValue(e.X);
            }
            base.OnMouseDown(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (_dragging) Value = XToValue(e.X);
            base.OnMouseMove(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            _dragging = false;
            base.OnMouseUp(e);
        }

        protected override void OnMouseEnter(EventArgs e) { _hovered = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hovered = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }

        protected override bool IsInputKey(Keys keyData)
        {
            switch (keyData)
            {
                case Keys.Left:
                case Keys.Right:
                case Keys.Up:
                case Keys.Down:
                    return true;
            }
            return base.IsInputKey(keyData);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            int step = 10;
            if (e.KeyCode == Keys.Left || e.KeyCode == Keys.Down) Value -= step;
            else if (e.KeyCode == Keys.Right || e.KeyCode == Keys.Up) Value += step;
            base.OnKeyDown(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            float cy = Height / 2f;
            float thumbX = ValueToX(_value);

            RectangleF back = new RectangleF(TrackLeft, cy - TrackHeight / 2f,
                TrackRight - TrackLeft, TrackHeight);
            using (GraphicsPath path = Theme.RoundRect(back, TrackHeight / 2f))
            using (Brush brush = new SolidBrush(Theme.TrackBack))
            {
                g.FillPath(brush, path);
            }

            RectangleF filled = new RectangleF(TrackLeft, cy - TrackHeight / 2f,
                Math.Max(2f, thumbX - TrackLeft), TrackHeight);
            using (GraphicsPath path = Theme.RoundRect(filled, TrackHeight / 2f))
            using (Brush brush = new SolidBrush(Theme.Accent))
            {
                g.FillPath(brush, path);
            }

            float d = ThumbDiameter;
            RectangleF thumb = new RectangleF(thumbX - d / 2f, cy - d / 2f, d, d);
            if (_hovered || _dragging || Focused)
            {
                using (Brush halo = new SolidBrush(Color.FromArgb(40, Theme.Accent)))
                {
                    g.FillEllipse(halo, thumb.X - 4f, thumb.Y - 4f, d + 8f, d + 8f);
                }
            }
            using (Brush knob = new SolidBrush(Color.White))
            {
                g.FillEllipse(knob, thumb);
            }
            using (Pen ring = new Pen(Theme.Accent, 2f))
            {
                g.DrawEllipse(ring, thumb.X + 1f, thumb.Y + 1f, d - 2f, d - 2f);
            }
        }
    }

    /// <summary>状态圆点，带呼吸感的实心圆。</summary>
    internal sealed class StatusDot : Control
    {
        private Color _dotColor = Theme.Neutral;

        public StatusDot()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.UserPaint | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
            Size = new Size(14, 14);
        }

        public Color DotColor
        {
            get { return _dotColor; }
            set { _dotColor = value; Invalidate(); }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (Brush halo = new SolidBrush(Color.FromArgb(50, _dotColor)))
            {
                g.FillEllipse(halo, 0, 0, Width - 1, Height - 1);
            }
            using (Brush dot = new SolidBrush(_dotColor))
            {
                g.FillEllipse(dot, 3, 3, Width - 7, Height - 7);
            }
        }
    }
}
