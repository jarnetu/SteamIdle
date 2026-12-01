using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using CheckBoxState = System.Windows.Forms.VisualStyles.CheckBoxState;

namespace SteamIdle
{
    internal enum ButtonTone { Neutral, Primary, Lavender, Blush }

    internal static class IdleTheme
    {
        internal static readonly Color Canvas = Color.FromArgb(244, 242, 250);
        internal static readonly Color Surface = Color.FromArgb(255, 254, 255);
        internal static readonly Color Ink = Color.FromArgb(42, 36, 66);
        internal static readonly Color Muted = Color.FromArgb(91, 83, 113);
        internal static readonly Color Accent = Color.FromArgb(92, 70, 150);
        internal static readonly Color Line = Color.FromArgb(222, 216, 237);
        internal static readonly Color Lavender = Color.FromArgb(236, 229, 250);
        internal static readonly Color Mint = Color.FromArgb(232, 245, 240);
        internal static readonly Color Blush = Color.FromArgb(250, 232, 239);
        internal static readonly Color Alert = Color.FromArgb(145, 52, 81);
        internal static readonly Color Green = Color.FromArgb(39, 103, 82);
        internal static readonly Font Body = new Font("Segoe UI", 10F);
        internal static readonly Font Small = new Font("Segoe UI", 9F);
        internal static readonly Font Semibold = new Font("Segoe UI Semibold", 10F);
        internal static readonly Font Section = new Font("Segoe UI Semibold", 13F);
        internal static readonly Font DialogTitle = new Font("Segoe UI Semibold", 19F);
        internal static readonly Font Wordmark = new Font("Segoe UI Semibold", 27F);

        internal static GraphicsPath Round(RectangleF rect, float radius)
        {
            var path = new GraphicsPath();
            float diameter = Math.Min(radius * 2, Math.Min(rect.Width, rect.Height));
            if (diameter <= 0)
                return path;
            path.AddArc(rect.X, rect.Y, diameter, diameter, 180, 90);
            path.AddArc(rect.Right - diameter, rect.Y, diameter, diameter, 270, 90);
            path.AddArc(rect.Right - diameter, rect.Bottom - diameter, diameter, diameter, 0, 90);
            path.AddArc(rect.X, rect.Bottom - diameter, diameter, diameter, 90, 90);
            path.CloseFigure();
            return path;
        }

        internal static void DrawBrand(Graphics graphics, Rectangle bounds)
        {
            if (bounds.Width < 1 || bounds.Height < 1)
                return;
            var state = graphics.Save();
            try
            {
                graphics.SmoothingMode = SmoothingMode.AntiAlias;
                graphics.TranslateTransform(bounds.X, bounds.Y);
                graphics.ScaleTransform(bounds.Width / 64F, bounds.Height / 64F);
                var square = new RectangleF(2, 2, 60, 60);
                using (var shape = Round(square, 17))
                using (var fill = new LinearGradientBrush(square, Color.FromArgb(165, 140, 219), Accent, 54))
                {
                    graphics.FillPath(fill, shape);
                    using (var track = new Pen(Color.FromArgb(118, 237, 226, 255), 1.8F) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                        graphics.DrawArc(track, 9, 8, 46, 46, 154, 104);
                    using (var arm = new Pen(Color.FromArgb(252, 246, 255), 6.5F) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                    using (var ring = new Pen(Color.FromArgb(252, 246, 255), 4F))
                    {
                        graphics.DrawLines(arm, new[] { new PointF(13, 29), new PointF(23, 43), new PointF(42, 25) });
                        graphics.FillEllipse(fill, 16, 36, 14, 14);
                        graphics.FillEllipse(fill, 32, 15, 20, 20);
                        graphics.DrawEllipse(ring, 16, 36, 14, 14);
                        graphics.DrawEllipse(ring, 32, 15, 20, 20);
                    }
                    using (var hub = new SolidBrush(Color.FromArgb(238, 222, 252)))
                        graphics.FillEllipse(hub, 39, 22, 6, 6);
                }
                using (var mint = new SolidBrush(Color.FromArgb(184, 249, 219)))
                    graphics.FillEllipse(mint, 46, 44, 8, 8);
            }
            finally { graphics.Restore(state); }
        }

        internal static void StyleWindow(Form form)
        {
            form.AutoScaleMode = AutoScaleMode.Dpi;
            form.AutoScaleDimensions = new SizeF(96, 96);
            form.Font = Body;
            form.BackColor = Canvas;
            form.ForeColor = Ink;
            form.HandleCreated += (sender, e) =>
            {
                if (SystemInformation.HighContrast)
                    return;
                int caption = ColorTranslator.ToWin32(Canvas);
                int text = ColorTranslator.ToWin32(Ink);
                DwmSetWindowAttribute(form.Handle, 35, ref caption, sizeof(int));
                DwmSetWindowAttribute(form.Handle, 36, ref text, sizeof(int));
            };
        }

        internal static Icon LoadBrandIcon(Size size)
        {
            using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("SteamIdle.Brand.ico"))
                return stream == null ? (Icon)SystemIcons.Application.Clone() : new Icon(stream, size);
        }

        internal static Form Dialog(Form owner, string title, Size size, bool resizable = false)
        {
            var form = new Form { Text = title, StartPosition = FormStartPosition.CenterParent,
                FormBorderStyle = resizable ? FormBorderStyle.Sizable : FormBorderStyle.FixedDialog,
                ClientSize = size, Icon = owner.Icon, ShowInTaskbar = false, MinimizeBox = false, MaximizeBox = false };
            StyleWindow(form);
            return form;
        }

        internal static Label Label(string text, Font font, Color color, ContentAlignment align = ContentAlignment.MiddleLeft)
        {
            return new Label { Text = text, Font = font, ForeColor = color, BackColor = Color.Transparent,
                AutoEllipsis = true, Dock = DockStyle.Fill, TextAlign = align, Margin = Padding.Empty };
        }

        internal static void SetPlaceholder(TextBox field, string placeholder)
        {
            field.HandleCreated += (sender, e) => SendMessage(field.Handle, 0x1501, new IntPtr(1), placeholder);
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr SendMessage(IntPtr hwnd, int message, IntPtr parameter, string text);

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
    }

    internal sealed class IdleButton : Button
    {
        private readonly ButtonTone _tone;
        private bool _hover;
        private bool _pressed;
        private float _amount;
        private Timer _animation;

        internal IdleButton(string text, ButtonTone tone)
        {
            _tone = tone;
            Text = text;
            Font = IdleTheme.Semibold;
            AutoSize = true;
            MinimumSize = new Size(80, 36);
            Height = 36;
            Margin = new Padding(0, 0, 8, 0);
            Padding = new Padding(11, 0, 11, 0);
            FlatStyle = FlatStyle.Flat;
            FlatAppearance.BorderSize = 0;
            UseVisualStyleBackColor = false;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.Opaque | ControlStyles.ResizeRedraw, true);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            PaintBackdrop(e.Graphics);
            if (Width < 3 || Height < 3)
                return;
            bool contrast = SystemInformation.HighContrast;
            var normal = _tone == ButtonTone.Primary ? IdleTheme.Accent : _tone == ButtonTone.Lavender ? IdleTheme.Lavender :
                _tone == ButtonTone.Blush ? IdleTheme.Blush : IdleTheme.Surface;
            var hover = _tone == ButtonTone.Primary ? Color.FromArgb(75, 55, 131) : _tone == ButtonTone.Blush ?
                Color.FromArgb(243, 212, 225) : Color.FromArgb(222, 209, 247);
            Color fill = !Enabled ? Color.FromArgb(235, 232, 242) : Blend(normal, hover, _pressed ? 1F : _amount);
            Color ink = !Enabled ? IdleTheme.Muted : _tone == ButtonTone.Primary ? Color.White :
                _tone == ButtonTone.Blush ? IdleTheme.Alert : _tone == ButtonTone.Lavender ? IdleTheme.Accent : IdleTheme.Ink;
            Color border = Focused && ShowFocusCues ? IdleTheme.Accent :
                Enabled && _tone == ButtonTone.Primary ? fill : IdleTheme.Line;
            if (contrast)
            {
                fill = _hover && Enabled ? SystemColors.Highlight : SystemColors.Control;
                ink = !Enabled ? SystemColors.GrayText : _hover ? SystemColors.HighlightText : SystemColors.ControlText;
                border = SystemColors.WindowText;
            }

            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            float scale = e.Graphics.DpiX / 96F;
            using (var path = IdleTheme.Round(new RectangleF(1, 1, Width - 3, Height - 3), 10 * scale))
            using (var brush = new SolidBrush(fill))
            using (var pen = new Pen(border, Focused && ShowFocusCues ? 2F * scale : Math.Max(1F, scale)))
            {
                e.Graphics.FillPath(brush, path);
                e.Graphics.DrawPath(pen, path);
            }
            var text = new Rectangle(6, 1, Math.Max(1, Width - 12), Height - 3);
            TextRenderer.DrawText(e.Graphics, Text, Font, text, ink, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
                TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);
            if (Focused && ShowFocusCues)
            {
                text.Inflate(-1, -4);
                ControlPaint.DrawFocusRectangle(e.Graphics, text, ink, fill);
            }
        }

        private void PaintBackdrop(Graphics graphics)
        {
            var offset = Location;
            Control container = Parent;
            while (container != null && !(container is IdleCard))
            {
                offset.Offset(container.Location);
                container = container.Parent;
            }

            var card = container as IdleCard;
            Color background = card != null ? IdleTheme.Canvas : Parent == null ? BackColor : Parent.BackColor;
            if (background.A < 255)
                background = IdleTheme.Canvas;
            using (var brush = new SolidBrush(SystemInformation.HighContrast ? SystemColors.Control : background))
                graphics.FillRectangle(brush, ClientRectangle);

            if (card != null)
            {
                var state = graphics.Save();
                graphics.TranslateTransform(-offset.X, -offset.Y);
                card.PaintSurface(graphics);
                graphics.Restore(state);
            }
        }

        private static Color Blend(Color a, Color b, float factor)
        {
            return Color.FromArgb((int)(a.R + (b.R - a.R) * factor), (int)(a.G + (b.G - a.G) * factor),
                (int)(a.B + (b.B - a.B) * factor));
        }

        private void SetHover(bool hover)
        {
            _hover = hover;
            if (SystemInformation.HighContrast || !SystemInformation.UIEffectsEnabled || !SystemInformation.IsMenuAnimationEnabled)
            {
                _amount = hover ? 1F : 0F;
                Invalidate();
                return;
            }
            if (_animation == null)
            {
                _animation = new Timer { Interval = 16 };
                _animation.Tick += (sender, e) =>
                {
                    _amount = _hover ? Math.Min(1F, _amount + 0.16F) : Math.Max(0F, _amount - 0.16F);
                    if (_amount == (_hover ? 1F : 0F)) _animation.Stop();
                    Invalidate();
                };
            }
            _animation.Start();
        }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); SetHover(true); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); SetHover(false); }
        protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); _pressed = e.Button == MouseButtons.Left; Invalidate(); }
        protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); _pressed = false; Invalidate(); }
        protected override void OnMouseCaptureChanged(EventArgs e) { base.OnMouseCaptureChanged(e); _pressed = false; Invalidate(); }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
        protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); _pressed = false; Invalidate(); }

        protected override void Dispose(bool disposing)
        {
            if (disposing && _animation != null) _animation.Dispose();
            base.Dispose(disposing);
        }
    }

    internal sealed class IdleCard : TableLayoutPanel
    {
        private readonly Color _fill;
        private readonly bool _hero;

        internal IdleCard(int rows, Color fill, bool hero = false)
        {
            _fill = fill;
            _hero = hero;
            RowCount = rows;
            ColumnCount = 1;
            Margin = Padding.Empty;
            Dock = DockStyle.Fill;
            BackColor = Color.Transparent;
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.SupportsTransparentBackColor | ControlStyles.ResizeRedraw, true);
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            base.OnPaintBackground(e);
            PaintSurface(e.Graphics);
        }

        internal void PaintSurface(Graphics graphics)
        {
            if (Width < 3 || Height < 3)
                return;
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            var bounds = new Rectangle(1, 1, Width - 3, Height - 3);
            float scale = graphics.DpiX / 96F;
            using (var path = IdleTheme.Round(bounds, 17F * scale))
            using (Brush fill = _hero && !SystemInformation.HighContrast ?
                (Brush)new LinearGradientBrush(bounds, IdleTheme.Lavender, Color.FromArgb(225, 236, 248), 15) :
                new SolidBrush(SystemInformation.HighContrast ? SystemColors.Control : _fill))
            using (var border = new Pen(SystemInformation.HighContrast ? SystemColors.WindowText : IdleTheme.Line))
            {
                graphics.FillPath(fill, path);
                if (_hero && !SystemInformation.HighContrast)
                {
                    var state = graphics.Save();
                    graphics.SetClip(path, CombineMode.Intersect);
                    using (var rings = new Pen(Color.FromArgb(95, 255, 255, 255), 1.3F * scale))
                        for (int i = 0; i < 3; ++i)
                        {
                            float size = (124F + i * 39) * scale;
                            graphics.DrawEllipse(rings, Width - size / 2 - 180 * scale, -size * 0.38F, size, size);
                        }
                    graphics.Restore(state);
                }
                graphics.DrawPath(border, path);
            }
        }
    }

    internal sealed class IdleBrand : Control
    {
        internal IdleBrand()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            int size = Math.Min(ClientSize.Width, ClientSize.Height);
            IdleTheme.DrawBrand(e.Graphics, new Rectangle((Width - size) / 2, (Height - size) / 2, size, size));
        }
    }

    internal sealed class IdleMenuColors : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground { get { return IdleTheme.Surface; } }
        public override Color MenuBorder { get { return IdleTheme.Line; } }
        public override Color MenuItemSelected { get { return IdleTheme.Lavender; } }
        public override Color MenuItemBorder { get { return IdleTheme.Lavender; } }
        public override Color ImageMarginGradientBegin { get { return IdleTheme.Canvas; } }
        public override Color ImageMarginGradientMiddle { get { return IdleTheme.Canvas; } }
        public override Color ImageMarginGradientEnd { get { return IdleTheme.Canvas; } }
        public override Color SeparatorDark { get { return IdleTheme.Line; } }
    }

    internal sealed class IdleLibrary : ListView
    {
        private readonly ImageList _rowSize;
        private readonly Bitmap _spacer;

        internal IdleLibrary()
        {
            DoubleBuffered = true;
            BorderStyle = BorderStyle.None;
            OwnerDraw = true;
            BackColor = IdleTheme.Surface;
            ForeColor = IdleTheme.Ink;
            Font = IdleTheme.Body;
            ShowItemToolTips = true;
            _rowSize = new ImageList { ImageSize = new Size(1, 32), ColorDepth = ColorDepth.Depth8Bit };
            _spacer = new Bitmap(1, 32);
            _rowSize.Images.Add(_spacer);
            SmallImageList = _rowSize;
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            if (_rowSize == null)
                return;
            using (var graphics = CreateGraphics())
                _rowSize.ImageSize = new Size(1, Math.Min(256, (int)Math.Round(32 * graphics.DpiY / 96F)));
        }

        internal void HideHorizontalScroll()
        {
            if (IsHandleCreated)
                ShowScrollBar(Handle, 0, false);
        }

        [DllImport("user32.dll")]
        private static extern bool ShowScrollBar(IntPtr hwnd, int bar, bool show);

        protected override void OnDrawColumnHeader(DrawListViewColumnHeaderEventArgs e)
        {
            if (SystemInformation.HighContrast) { e.DrawDefault = true; return; }
            using (var background = new SolidBrush(IdleTheme.Lavender)) e.Graphics.FillRectangle(background, e.Bounds);
            var text = Rectangle.Inflate(e.Bounds, -9, 0);
            if (e.ColumnIndex == 0) { text.X += 17; text.Width -= 17; }
            TextRenderer.DrawText(e.Graphics, e.Header.Text, IdleTheme.Semibold, text, IdleTheme.Ink,
                TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | (e.Header.TextAlign == HorizontalAlignment.Right ?
                TextFormatFlags.Right : TextFormatFlags.Left));
        }

        protected override void OnDrawItem(DrawListViewItemEventArgs e)
        {
            // Windows can call DrawItem without DrawSubItem when the pointer enters a row.
            e.DrawDefault = SystemInformation.HighContrast;
        }

        protected override void OnDrawSubItem(DrawListViewSubItemEventArgs e)
        {
            if (SystemInformation.HighContrast) { e.DrawDefault = true; return; }
            var bounds = e.Bounds;
            if (e.ColumnIndex == 0)
                bounds.Width = Columns[0].Width;

            Color rowColor = e.Item.Selected ? Color.FromArgb(232, 224, 249) :
                e.ItemIndex % 2 == 0 ? IdleTheme.Surface : Color.FromArgb(249, 246, 253);
            using (var background = new SolidBrush(rowColor)) e.Graphics.FillRectangle(background, bounds);

            if (e.ColumnIndex == 0)
            {
                var check = e.Item.Checked ? CheckBoxState.CheckedNormal : CheckBoxState.UncheckedNormal;
                Size glyph = CheckBoxRenderer.GetGlyphSize(e.Graphics, check);
                CheckBoxRenderer.DrawCheckBox(e.Graphics,
                    new Point(bounds.Left + 2, bounds.Top + (bounds.Height - glyph.Height) / 2), check);
                int indent = glyph.Width + 11;
                bounds.X += indent;
                bounds.Width -= indent;
            }
            else { bounds.X += 9; bounds.Width -= 9; }
            bounds.Width -= 9;
            if (bounds.Width < 1)
                return;
            if (e.ColumnIndex == 2 && e.SubItem.Text.Length > 0)
            {
                int height = Math.Min(bounds.Height - 4, TextRenderer.MeasureText(e.SubItem.Text, IdleTheme.Small).Height + 5);
                int width = Math.Min(bounds.Width, TextRenderer.MeasureText(e.SubItem.Text, IdleTheme.Small).Width + 16);
                var badge = new Rectangle(bounds.X, bounds.Y + (bounds.Height - height) / 2, width, height);
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                using (var path = IdleTheme.Round(badge, 8))
                using (var fill = new SolidBrush(IdleTheme.Mint)) e.Graphics.FillPath(fill, path);
                TextRenderer.DrawText(e.Graphics, e.SubItem.Text, IdleTheme.Small, badge, IdleTheme.Green,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
                return;
            }
            TextRenderer.DrawText(e.Graphics, e.SubItem.Text, Font, bounds, e.ColumnIndex == 0 ? IdleTheme.Ink : IdleTheme.Muted,
                TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix |
                (e.Header.TextAlign == HorizontalAlignment.Right ? TextFormatFlags.Right : TextFormatFlags.Left));
            if (e.ColumnIndex == 0 && e.Item.Focused && Focused && ShowFocusCues)
                ControlPaint.DrawFocusRectangle(e.Graphics, Rectangle.Inflate(bounds, 0, -3), IdleTheme.Ink, IdleTheme.Lavender);
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (disposing) { _rowSize.Dispose(); _spacer.Dispose(); }
        }
    }
}
