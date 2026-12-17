#nullable enable
using FluentWinForms.Core;
using SkiaSharp;
using SkiaSharp.Views.Desktop;
using System;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Windows.Forms;

namespace FluentWinForms.Panel_Controls
{
    public enum PanelBackdropStyle { Solid, Gradient, Glass }

    [Designer("System.Windows.Forms.Design.ParentControlDesigner, System.Design")]
    [ToolboxItem(true)]
    [DesignTimeVisible(true)]
    [Description("Panel Estático Premium. Cero Ripple, Captura estática, transparencia real de Skia, y bordes perfectos.")]
    public class ModernGlassPanel : ModernControlBase
    {
        protected override AccessibleRole AccessibilityRole => AccessibleRole.Pane;
        // =========================================================
        // 🚫 OCULTANDO PROPIEDADES INNECESARIAS DE TU MOTOR 🚫
        // =========================================================
        [Browsable(false), EditorBrowsable(EditorBrowsableState.Never), DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public new bool UseAcrylic { get => base.UseAcrylic; set => base.UseAcrylic = value; }

        [Browsable(false), EditorBrowsable(EditorBrowsableState.Never), DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public new float FocusThickness { get => base.FocusThickness; set => base.FocusThickness = value; }

        // =========================================================
        // ✨ PROPIEDADES EXCLUSIVAS DEL PANEL ✨
        // =========================================================

        // 🔥 Nace por defecto en Glass
        private PanelBackdropStyle _backdropStyle = PanelBackdropStyle.Glass;
        [Category("Modern Appearance")]
        public PanelBackdropStyle BackdropStyle { get => _backdropStyle; set { _backdropStyle = value; InvalidateCaches(); } }

        private float _borderRadius = 15f;
        [Category("Modern Appearance")]
        public new float BorderRadius { get => _borderRadius; set { _borderRadius = Math.Max(0f, value); InvalidateCaches(); } }

        // 🔥 Borde blanquito premium por defecto (120 de opacidad)
        private Color _borderColor = Color.FromArgb(120, 255, 255, 255);
        [Category("Modern Appearance")]
        public new Color BorderColor { get => _borderColor; set { _borderColor = value; InvalidateCaches(); } }

        private float _gradientAngle = 135f; // CSS: diagonal TL→BR (equivalente al 45 antiguo)
        [Category("Modern Appearance")]
        public float GradientAngle { get => _gradientAngle; set { _gradientAngle = value % 360f; InvalidateCaches(); } }

        private Color _glassTint = Color.FromArgb(40, 255, 255, 255);
        [Category("Modern Appearance - Glass")]
        public Color GlassTint { get => _glassTint; set { _glassTint = value; InvalidateCaches(); } }

        private float _blurAmount = 25f;
        [Category("Modern Appearance - Glass")]
        public float BlurAmount { get => _blurAmount; set { _blurAmount = Math.Max(0f, value); InvalidateCaches(); } }

        // =========================================================
        // VARIABLES ESTÁTICAS Y SEGURAS
        // =========================================================
        private SKBitmap? _blurredCache;
        private SKBitmap? _sharpCache;
        private SKImage? _blurredCacheImage;
        private SKImage? _sharpCacheImage;
        private bool _cacheDirty = true;

        public ModernGlassPanel()
        {
            SetStyle(ControlStyles.ContainerControl | ControlStyles.SupportsTransparentBackColor | ControlStyles.OptimizedDoubleBuffer, true);
            BackColor = Color.Transparent;
            try { base.UseAcrylic = false; } catch { }
            EnableHover = false; // 🔥 Sin safe zone — el panel no tiene hover effects
            BorderThickness = 0;
            FocusThickness = 0;

        }       
        // 🛑 SILENCIADOS PARA CERO RIPPLE 🛑
        protected override void OnMouseDown(MouseEventArgs e) { /* SILENCIADO */ }
        protected override void OnMouseUp(MouseEventArgs e) { /* SILENCIADO */ }
        protected override void OnMouseMove(MouseEventArgs e) { /* SILENCIADO */ }
        protected override void OnMouseEnter(EventArgs e) { /* SILENCIADO */ }
        protected override void OnMouseLeave(EventArgs e) { /* SILENCIADO */ }
        // Panel no necesita HWND expandido — cero hover scale, cero translate
        protected override void UpdatePhysicalBounds(bool presentImmediately = false) { }

        private void InvalidateCaches()
        {
            _cacheDirty = true;
            Invalidate();
        }

        protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); InvalidateCaches(); }
        protected override void OnResize(EventArgs e) { base.OnResize(e); InvalidateCaches(); }
        protected override void OnMove(EventArgs e) { base.OnMove(e); InvalidateCaches(); }

        // =========================================================
        // 📸 CAPTURA ESTÁTICA
        // =========================================================
        private void GenerateStaticCache()
        {
            if (DesignMode || Parent == null || Width <= 0 || Height <= 0) return;

            if (_backdropStyle != PanelBackdropStyle.Glass)
            {
                _cacheDirty = false;
                return;
            }

            try
            {
                // Usamos bounds lógicos, no físicos — evita capturar el colchón de expansión
                int captureW = _logicalBounds.IsEmpty ? Width : (int)_logicalBounds.Width;
                int captureH = _logicalBounds.IsEmpty ? Height : (int)_logicalBounds.Height;
                int captureX = _logicalBounds.IsEmpty ? Left : _logicalBounds.X;
                int captureY = _logicalBounds.IsEmpty ? Top : _logicalBounds.Y;

                using (Bitmap bmp = new Bitmap(Math.Max(1, captureW), Math.Max(1, captureH)))
                {
                    using (Graphics g = Graphics.FromImage(bmp))
                    {
                        g.Clear(Color.Transparent);
                        g.TranslateTransform(-captureX, -captureY);

                        using (var pe = new PaintEventArgs(g, Parent.ClientRectangle))
                            InvokePaintBackground(Parent, pe);

                        int myIndex = Parent.Controls.GetChildIndex(this);
                        for (int i = Parent.Controls.Count - 1; i > myIndex; i--)
                        {
                            Control c = Parent.Controls[i];
                            var logicalRect = _logicalBounds.IsEmpty ? this.Bounds : Rectangle.Round(_logicalBounds);
                            if (!c.Visible || !c.Bounds.IntersectsWith(logicalRect)) continue;
                            if (c.GetType().FullName?.Contains("AxHost") == true) continue;

                            int cw = Math.Max(1, c.Width);
                            int ch = Math.Max(1, c.Height);

                            Bitmap cBmp = AcrylicHelper.BitmapPool.Rent(cw, ch);
                            try
                            {
                                c.DrawToBitmap(cBmp, new Rectangle(0, 0, cw, ch));
                                g.DrawImageUnscaled(cBmp, c.Left, c.Top);
                            }
                            finally { AcrylicHelper.BitmapPool.Return(cBmp); }
                        }
                    }

                    using (var ms = new System.IO.MemoryStream())
                    {
                        bmp.Save(ms, ImageFormat.Png);
                        ms.Position = 0;

                        using (var rawSkia = SKBitmap.Decode(ms))
                        {
                            _sharpCache?.Dispose();
                            _sharpCache = rawSkia.Copy();

                            _blurredCache?.Dispose();
                            _blurredCache = new SKBitmap(rawSkia.Info);

                            using (var canvas = new SKCanvas(_blurredCache))
                            {
                                canvas.Clear(SKColors.Transparent);
                                _blurredCache?.Dispose();
                                _blurredCache = new SKBitmap(rawSkia.Width, rawSkia.Height);

                                if (_blurAmount > 0)
                                {
                                    int pad = (int)Math.Ceiling(S(_blurAmount)) + 2;
                                    int pw = rawSkia.Width + pad * 2;
                                    int ph = rawSkia.Height + pad * 2;

                                    using (var padded = new SKBitmap(pw, ph))
                                    using (var pc = new SKCanvas(padded))
                                    {
                                        pc.Clear(SKColors.Transparent);
                                        using (var rawSkiaImg = SKImage.FromBitmap(rawSkia))
                                            pc.DrawImage(rawSkiaImg, pad, pad, SKSamplingOptions.Default);

                                        using (var blurred = new SKBitmap(pw, ph))
                                        using (var bc = new SKCanvas(blurred))
                                        using (var bp = new SKPaint { ImageFilter = SKImageFilter.CreateBlur(S(_blurAmount), S(_blurAmount), SKShaderTileMode.Clamp) })
                                        {
                                            using (var paddedImg = SKImage.FromBitmap(padded))
                                                bc.DrawImage(paddedImg, 0, 0, SKSamplingOptions.Default, bp);

                                            using (var fc = new SKCanvas(_blurredCache))
                                            using (var blurredImg = SKImage.FromBitmap(blurred))
                                                fc.DrawImage(blurredImg,
                                                    new SKRect(pad, pad, pad + rawSkia.Width, pad + rawSkia.Height),
                                                    new SKRect(0, 0, rawSkia.Width, rawSkia.Height),
                                                    new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None));
                                        }
                                    }
                                }
                                else
                                {
                                    using (var fc = new SKCanvas(_blurredCache))
                                    using (var rawSkiaImg = SKImage.FromBitmap(rawSkia))
                                        fc.DrawImage(rawSkiaImg, 0, 0, SKSamplingOptions.Default);
                                }
                            }
                        }
                    }
                }
            }
            catch { }
            finally
            {
                _blurredCacheImage?.Dispose();
                _blurredCacheImage = _blurredCache != null ? SKImage.FromBitmap(_blurredCache) : null;
                _sharpCacheImage?.Dispose();
                _sharpCacheImage = _sharpCache != null ? SKImage.FromBitmap(_sharpCache) : null;
                _cacheDirty = false;
            }
        }

        private static void GetGradientPoints(float width, float height, float angle, out SKPoint start, out SKPoint end)
        {
            // Misma semántica CSS que el motor de nodos: 0 = abajo→arriba,
            // 90 = izquierda→derecha, 135 = diagonal superior-izquierda→
            // inferior-derecha. La longitud es la de CSS Images.
            if (!float.IsFinite(angle)) angle = 0f;

            float angleRad = angle * (float)(Math.PI / 180f);
            float dirX = (float)Math.Sin(angleRad);
            float dirY = -(float)Math.Cos(angleRad);
            float length = Math.Max(1f,
                Math.Abs(width * dirX) + Math.Abs(height * dirY));
            float cx = width / 2f;
            float cy = height / 2f;
            float halfX = dirX * length / 2f;
            float halfY = dirY * length / 2f;
            start = new SKPoint(cx - halfX, cy - halfY);
            end = new SKPoint(cx + halfX, cy + halfY);
        }

        // =========================================================
        // 🎨 RENDERIZADO FINAL "TUANI"
        // =========================================================
        protected override void PaintSkia(SKCanvas canvas, SKRect contentRect, SKRect paddedRect)
        {
            // Usamos bounds lógicos si el HWND está expandido — evita pintar en el colchón invisible
            if (!_logicalBounds.IsEmpty && EngineOffset != PointF.Empty)
            {
                float w = _logicalBounds.Width;
                float h = _logicalBounds.Height;
                contentRect = new SKRect(EngineOffset.X, EngineOffset.Y, EngineOffset.X + w, EngineOffset.Y + h);
                paddedRect = contentRect;
            }

            float rad = S(_borderRadius);
            canvas.Clear(SKColors.Transparent);

            // 🛠️ EL FIX: Usamos contentRect en lugar de paddedRect. 
            // Así el fondo y el cristal ignoran el grosor del borde y llenan el 100% del panel.
            using var pathBuilder = new SKPathBuilder();
            pathBuilder.AddRoundRect(contentRect, rad, rad);
            using (var path = pathBuilder.Detach())
            {

                // 🛠️ MODO DISEÑADOR
                if (DesignMode)
                {
                    if (BackdropStyle == PanelBackdropStyle.Glass)
                    {
                        using (var preview = new SKPaint { Color = new SKColor(180, 180, 180, 80), Style = SKPaintStyle.Fill, IsAntialias = true })
                            canvas.DrawPath(path, preview);
                        using (var tint = new SKPaint { Color = GlassTint.ToSKColor(), Style = SKPaintStyle.Fill, IsAntialias = true })
                            canvas.DrawPath(path, tint);
                    }
                    else if (BackdropStyle == PanelBackdropStyle.Gradient)
                    {
                        GetGradientPoints(contentRect.Width, contentRect.Height, _gradientAngle, out SKPoint p1, out SKPoint p2);
                        using (var shader = SKShader.CreateLinearGradient(p1, p2, new[] { BackgroundColor.ToSKColor(), BackgroundColor2.ToSKColor() }, new[] { 0f, 1f }, SKShaderTileMode.Clamp))
                        using (var grad = new SKPaint { Shader = shader, IsAntialias = true, IsDither = true })
                            canvas.DrawPath(path, grad);
                    }
                    else
                    {
                        using (var solid = new SKPaint { Color = BackgroundColor.ToSKColor(), Style = SKPaintStyle.Fill, IsAntialias = true })
                            canvas.DrawPath(path, solid);
                    }

                    if (BorderThickness > 0)
                    {
                        float offset = S(BorderThickness) / 2f;
                        float borderRad = Math.Max(0, rad - offset); // Curva perfecta para bordes
                        var borderRect = new SKRect(contentRect.Left + offset, contentRect.Top + offset, contentRect.Right - offset, contentRect.Bottom - offset);
                        using (var border = new SKPaint { Color = BorderColor.ToSKColor(), Style = SKPaintStyle.Stroke, StrokeWidth = S(BorderThickness), IsAntialias = true })
                            canvas.DrawRoundRect(borderRect, borderRad, borderRad, border);
                    }
                    return;
                }

                // 🚀 MODO EJECUCIÓN ESTÁTICO
                if (BackdropStyle == PanelBackdropStyle.Glass && (_cacheDirty || _blurredCache == null || _sharpCache == null))
                {
                    GenerateStaticCache();
                }

                if (BackdropStyle == PanelBackdropStyle.Glass)
                {
                    // Esquinas — sharp bitmap fuera del clip (rellena las esquinas con el fondo real)
                    if (_sharpCacheImage != null) canvas.DrawImage(_sharpCacheImage, 0, 0, SKSamplingOptions.Default);

                    canvas.Save();
                    canvas.ClipPath(path, SKClipOperation.Intersect, true);

                    if (_blurredCacheImage != null) canvas.DrawImage(_blurredCacheImage, 0, 0, SKSamplingOptions.Default);
                    using (var tint = new SKPaint { Color = GlassTint.ToSKColor(), Style = SKPaintStyle.Fill, IsAntialias = true })
                        canvas.DrawRect(contentRect, tint);

                    canvas.Restore();
                }
                else if (BackdropStyle == PanelBackdropStyle.Gradient)
                {
                    GetGradientPoints(contentRect.Width, contentRect.Height, _gradientAngle, out SKPoint p1, out SKPoint p2);
                    using (var shader = SKShader.CreateLinearGradient(p1, p2, new[] { BackgroundColor.ToSKColor(), BackgroundColor2.ToSKColor() }, new[] { 0f, 1f }, SKShaderTileMode.Clamp))
                    using (var grad = new SKPaint { Shader = shader, IsAntialias = true, IsDither = true })
                        canvas.DrawPath(path, grad);
                }
                else
                {
                    using (var solid = new SKPaint { Color = BackgroundColor.ToSKColor(), Style = SKPaintStyle.Fill, IsAntialias = true })
                        canvas.DrawPath(path, solid);
                }

                // 🌟 DIBUJADO DE BORDE PREMIUM
                if (BorderThickness > 0)
                {
                    // Metemos el borde exactamente la mitad de su grosor hacia adentro para que encaje como un guante
                    float offset = S(BorderThickness) / 2f;
                    float borderRad = Math.Max(0, rad - offset);

                    var borderRect = new SKRect(contentRect.Left + offset, contentRect.Top + offset, contentRect.Right - offset, contentRect.Bottom - offset);

                    using (var borderPaint = new SKPaint { Color = BorderColor.ToSKColor(), Style = SKPaintStyle.Stroke, StrokeWidth = S(BorderThickness), IsAntialias = true })
                    {
                        canvas.DrawRoundRect(borderRect, borderRad, borderRad, borderPaint);
                    }
                }
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _blurredCache?.Dispose();
                _blurredCache = null;
                _sharpCache?.Dispose();
                _sharpCache = null;
                _blurredCacheImage?.Dispose();
                _blurredCacheImage = null;
                _sharpCacheImage?.Dispose();
                _sharpCacheImage = null;
            }
            base.Dispose(disposing);
        }
    }
}