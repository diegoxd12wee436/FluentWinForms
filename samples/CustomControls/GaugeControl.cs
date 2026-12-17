#nullable enable
using System;
using System.ComponentModel;
using System.Drawing;
using System.Windows.Forms;
using FluentWinForms.Core;
using SkiaSharp;

namespace FluentWinForms.Samples
{
    /// <summary>
    /// Control de ejemplo creado desde cero (sin VisualNode): dibuja un gauge
    /// con Skia, lo anima con CustomAnimationLoop, responde al ratón y al
    /// teclado, y se declara accesible.
    /// EN: Example control built from scratch (no VisualNode): paints a gauge
    /// with Skia, animates through CustomAnimationLoop and exposes accessibility.
    /// </summary>
    [ToolboxItem(true)]
    [DesignTimeVisible(true)]
    [DefaultProperty(nameof(Value))]
    [Description("Gauge Fluent de ejemplo: Value, Minimum, Maximum y arrastre.")]
    public sealed class GaugeControl : ModernControlBase
    {
        private SKPaint? _paint;
        private SKFont? _font;

        private float _value = 50f;
        private float _displayValue = 50f;
        private bool _dragging;

        protected override AccessibleRole AccessibilityRole => AccessibleRole.Indicator;

        public GaugeControl()
        {
            Size = new Size(220, 180);
            SetStyle(ControlStyles.Selectable, true);
            TabStop = true;
        }

        [Category("Gauge")]
        [Description("Valor actual. Se recorta entre Minimum y Maximum.")]
        public float Value
        {
            get => _value;
            set
            {
                float clamped = Math.Clamp(value, Math.Min(Minimum, Maximum), Math.Max(Minimum, Maximum));
                if (Math.Abs(_value - clamped) < 0.001f) return;

                _value = clamped;
                ValueChanged?.Invoke(this, EventArgs.Empty);
                StartAnimation();
                RefreshVisuals();
            }
        }

        [Category("Gauge")]
        [Description("Valor mínimo de la escala.")]
        public float Minimum { get; set; }

        [Category("Gauge")]
        [Description("Valor máximo de la escala.")]
        public float Maximum { get; set; } = 100f;

        [Category("Gauge")]
        [Description("Salto de las flechas del teclado y de la acción accesible.")]
        public float Step { get; set; } = 5f;

        /// <summary>EN: Raised when Value changes. ES: Se dispara al cambiar Value.</summary>
        public event EventHandler? ValueChanged;

        // =====================================================================
        // DIBUJO
        // =====================================================================
        protected override void PaintSkia(SKCanvas canvas, SKRect contentRect, SKRect paddedRect)
        {
            float size = Math.Min(paddedRect.Width, paddedRect.Height);
            if (size <= 4f) return;

            float cx = paddedRect.MidX;
            float cy = paddedRect.MidY;
            float radius = (size / 2f) - S(10f);
            if (radius <= 2f) return;

            _paint ??= new SKPaint { IsAntialias = true };

            float fraction = Normalized(_displayValue);
            float valueAngle = StartAngle + (SweepAngle * fraction);

            var arcRect = new SKRect(cx - radius, cy - radius, cx + radius, cy + radius);

            // Pista de fondo
            _paint.Reset();
            _paint.IsAntialias = true;
            _paint.Style = SKPaintStyle.Stroke;
            _paint.StrokeWidth = S(7f);
            _paint.StrokeCap = SKStrokeCap.Round;
            _paint.Color = FluentDrawContext.Parse(AppTheme.Border).WithAlpha(150);
            canvas.DrawArc(arcRect, StartAngle, SweepAngle, false, _paint);

            // Marcas
            _paint.StrokeWidth = S(1.5f);
            _paint.Color = FluentDrawContext.Parse(AppTheme.TextMuted).WithAlpha(110);
            for (int i = 0; i <= 10; i++)
            {
                float angle = StartAngle + (SweepAngle * (i / 10f));
                var from = PointOnCircle(cx, cy, radius - S(4f), angle);
                var to = PointOnCircle(cx, cy, radius + S(2f), angle);
                canvas.DrawLine(from, to, _paint);
            }

            // Arco de valor
            _paint.StrokeWidth = S(7f);
            _paint.StrokeCap = SKStrokeCap.Round;
            _paint.Color = FluentDrawContext.Parse(IsFocusedControl ? AppTheme.PrimaryHover : AppTheme.Primary);
            canvas.DrawArc(arcRect, StartAngle, SweepAngle * fraction, false, _paint);

            // Aguja
            var tip = PointOnCircle(cx, cy, radius * 0.72f, valueAngle);
            _paint.StrokeWidth = S(2.5f);
            _paint.Color = FluentDrawContext.Parse(AppTheme.Text);
            canvas.DrawLine(new SKPoint(cx, cy), tip, _paint);

            // Buje central
            _paint.Style = SKPaintStyle.Fill;
            _paint.Color = FluentDrawContext.Parse(AppTheme.Primary);
            canvas.DrawCircle(cx, cy, S(5f), _paint);

            // Texto del valor
            _font ??= new SKFont();
            _font.Edging = SKFontEdging.Antialias;
            _font.Subpixel = false;
            _font.BaselineSnap = true;
            _font.Hinting = SKFontHinting.Full;
            _font.Size = MathF.Max(1f, MathF.Round(S(16f)));
            _font.Typeface = GetOrCreateTypeface("Segoe UI", bold: true, italic: false);

            _paint.Color = FluentDrawContext.Parse(AppTheme.Text);
            canvas.DrawText(
                MathF.Round(_displayValue).ToString("0"),
                cx,
                cy + (radius * 0.42f),
                SKTextAlign.Center,
                _font,
                _paint);

            // Anillo de foco
            if (IsFocusedControl)
            {
                _paint.Style = SKPaintStyle.Stroke;
                _paint.StrokeWidth = S(1.5f);
                _paint.Color = FluentDrawContext.Parse(AppTheme.Primary).WithAlpha(120);
                canvas.DrawCircle(cx, cy, radius + S(6f), _paint);
            }
        }

        // =====================================================================
        // ANIMACIÓN
        // =====================================================================
        protected override bool CustomAnimationLoop(float dt, float step)
        {
            if (dt > 100f) dt = 100f;

            float target = _value;
            float delta = target - _displayValue;
            if (MathF.Abs(delta) < 0.05f)
            {
                if (_displayValue != target)
                {
                    _displayValue = target;
                    RefreshVisuals();
                }
                return false;
            }

            float easedStep = MathF.Abs(delta) * MathF.Min(1f, dt / 90f);
            _displayValue += MathF.Sign(delta) * MathF.Max(0.35f, easedStep);
            RefreshVisuals();
            return true;
        }

        // =====================================================================
        // ENTRADA
        // =====================================================================
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;

            _dragging = true;
            Capture = true;
            Focus();
            SetValueFromPoint(ToLocalPoint(e.Location));
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (_dragging) SetValueFromPoint(ToLocalPoint(e.Location));
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (!_dragging) return;

            _dragging = false;
            Capture = false;
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            if (!Capture) _dragging = false;
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            switch (e.KeyCode)
            {
                case Keys.Left:
                case Keys.Down:
                    Value -= Step;
                    e.Handled = true;
                    break;
                case Keys.Right:
                case Keys.Up:
                    Value += Step;
                    e.Handled = true;
                    break;
                case Keys.Home:
                    Value = Minimum;
                    e.Handled = true;
                    break;
                case Keys.End:
                    Value = Maximum;
                    e.Handled = true;
                    break;
            }

            base.OnKeyDown(e);
        }

        protected override void PerformAccessibleAction()
        {
            Value += Step;
        }

        // =====================================================================
        // UTILIDADES
        // =====================================================================
        private const float StartAngle = 135f;
        private const float SweepAngle = 270f;

        private float Normalized(float value)
        {
            float min = Math.Min(Minimum, Maximum);
            float max = Math.Max(Minimum, Maximum);
            float range = max - min;
            if (range <= 0.0001f) return 0f;
            return Math.Clamp((value - min) / range, 0f, 1f);
        }

        private void SetValueFromPoint(PointF point)
        {
            float cx = Width / 2f;
            float cy = Height / 2f;

            float dx = point.X - cx;
            float dy = point.Y - cy;
            if (MathF.Abs(dx) < 0.01f && MathF.Abs(dy) < 0.01f) return;

            float angle = MathF.Atan2(dy, dx) * (180f / MathF.PI);
            if (angle < StartAngle) angle += 360f;

            float fraction = Math.Clamp((angle - StartAngle) / SweepAngle, 0f, 1f);
            Value = Minimum + ((Maximum - Minimum) * fraction);
        }

        private static SKPoint PointOnCircle(float cx, float cy, float radius, float angleDegrees)
        {
            float rad = angleDegrees * (MathF.PI / 180f);
            return new SKPoint(
                cx + (radius * MathF.Cos(rad)),
                cy + (radius * MathF.Sin(rad)));
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _paint?.Dispose();
                _paint = null;
                _font?.Dispose();
                _font = null;
            }

            base.Dispose(disposing);
        }
    }
}
