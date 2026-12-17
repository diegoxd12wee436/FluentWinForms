#nullable enable
using SkiaSharp;
using System;
using System.Collections.Generic;
using System.Drawing;

namespace FluentWinForms.Core
{
    /// <summary>
    /// Estilo de relleno para las formas del contexto de dibujo.
    /// EN: Fill style for draw-context shapes.
    /// </summary>
    public enum FluentShapeStyle
    {
        /// <summary>EN: Filled shape. ES: Forma rellena.</summary>
        Fill = 0,

        /// <summary>EN: Outlined shape. ES: Forma solo con contorno.</summary>
        Stroke = 1,

        /// <summary>EN: Filled shape plus outline. ES: Forma rellena con contorno.</summary>
        FillAndStroke = 2
    }

    /// <summary>
    /// Contexto de dibujo para un nodo del árbol visual. Trabaja en DIPs:
    /// <see cref="Width"/> y <see cref="Height"/> son el tamaño lógico del nodo y
    /// todos los helpers multiplican por <see cref="Density"/> antes de dibujar.
    /// El canvas llega trasladado al origen del nodo y recortado a su rect.
    /// EN: Draw context for a visual-tree node. Works in DIPs; the canvas is
    /// already translated to the node origin and clipped to its rect.
    /// </summary>
    public readonly struct FluentDrawContext
    {
        // Paint/font/path reutilizados por hilo. El dibujo es secuencial en el
        // hilo UI y cada primitiva se rasteriza al instante, así que compartir
        // estas instancias evita una allocation por forma y por frame.
        [ThreadStatic] private static SKPaint? _paint;
        [ThreadStatic] private static SKFont? _font;

        // Caché de colores ya parseados: en un DrawAction las cadenas hex se
        // repiten en cada frame, así que tras el primero no hay parseo ni
        // allocations. Por hilo, igual que las pinturas.
        [ThreadStatic] private static Dictionary<string, SKColor>? _colorCache;
        private const int ColorCacheLimit = 64;

        private readonly SKCanvas _canvas;
        private readonly float _density;

        internal FluentDrawContext(
            SKCanvas canvas,
            float widthPhysical,
            float heightPhysical,
            float density,
            bool isHovered,
            bool isPressed,
            bool isFocused,
            bool isEnabled)
        {
            _canvas = canvas ?? throw new ArgumentNullException(nameof(canvas));
            _density = density > 0.01f ? density : 1f;

            Width = MathF.Max(0f, widthPhysical / _density);
            Height = MathF.Max(0f, heightPhysical / _density);
            IsHovered = isHovered;
            IsPressed = isPressed;
            IsFocused = isFocused;
            IsEnabled = isEnabled;
        }

        /// <summary>EN: Canvas already translated and clipped to the node. ES: Canvas ya trasladado y recortado al nodo.</summary>
        public SKCanvas Canvas => _canvas;

        /// <summary>EN: Node width in DIPs. ES: Ancho del nodo en DIPs.</summary>
        public float Width { get; }

        /// <summary>EN: Node height in DIPs. ES: Alto del nodo en DIPs.</summary>
        public float Height { get; }

        /// <summary>EN: DPI factor (1.0 = 96 DPI). ES: Factor de DPI (1.0 = 96 DPI).</summary>
        public float Density => _density;

        /// <summary>EN: Pointer is over this node. ES: El puntero está sobre este nodo.</summary>
        public bool IsHovered { get; }

        /// <summary>EN: This node is pressed. ES: Este nodo está presionado.</summary>
        public bool IsPressed { get; }

        /// <summary>EN: The host control has focus. ES: El control host tiene el foco.</summary>
        public bool IsFocused { get; }

        /// <summary>EN: The node and its control are enabled. ES: El nodo y su control están habilitados.</summary>
        public bool IsEnabled { get; }

        /// <summary>EN: Converts DIPs to device pixels. ES: Convierte DIPs a píxeles físicos.</summary>
        public float Px(float dip) => dip * _density;

        // =====================================================================
        // FORMAS
        // =====================================================================

        /// <summary>EN: Draws a line. ES: Dibuja una línea.</summary>
        public FluentDrawContext Line(float x1, float y1, float x2, float y2, string color, float thickness = 1f)
            => Line(x1, y1, x2, y2, Parse(color), thickness);

        /// <summary>EN: Draws a line. ES: Dibuja una línea.</summary>
        public FluentDrawContext Line(float x1, float y1, float x2, float y2, SKColor color, float thickness = 1f)
        {
            var paint = TakePaint(color, SKPaintStyle.Stroke, thickness);
            _canvas.DrawLine(Px(x1), Px(y1), Px(x2), Px(y2), paint);
            return this;
        }

        /// <summary>EN: Draws a circle. ES: Dibuja un círculo.</summary>
        public FluentDrawContext Circle(float cx, float cy, float radius, string color,
            FluentShapeStyle style = FluentShapeStyle.Fill, float strokeWidth = 1f)
            => Circle(cx, cy, radius, Parse(color), style, strokeWidth);

        /// <summary>EN: Draws a circle. ES: Dibuja un círculo.</summary>
        public FluentDrawContext Circle(float cx, float cy, float radius, SKColor color,
            FluentShapeStyle style = FluentShapeStyle.Fill, float strokeWidth = 1f)
        {
            float r = Px(radius);
            if (r <= 0f) return this;

            var paint = TakePaint(color, ToPaintStyle(style), strokeWidth);
            _canvas.DrawCircle(Px(cx), Px(cy), r, paint);
            return this;
        }

        /// <summary>EN: Draws a rectangle with optional corner radius. ES: Dibuja un rectángulo con radio opcional.</summary>
        public FluentDrawContext Rectangle(float x, float y, float width, float height, string color,
            float radius = 0f, FluentShapeStyle style = FluentShapeStyle.Fill, float strokeWidth = 1f)
            => Rectangle(x, y, width, height, Parse(color), radius, style, strokeWidth);

        /// <summary>EN: Draws a rectangle with optional corner radius. ES: Dibuja un rectángulo con radio opcional.</summary>
        public FluentDrawContext Rectangle(float x, float y, float width, float height, SKColor color,
            float radius = 0f, FluentShapeStyle style = FluentShapeStyle.Fill, float strokeWidth = 1f)
        {
            float w = Px(width);
            float h = Px(height);
            if (w <= 0f || h <= 0f) return this;

            var paint = TakePaint(color, ToPaintStyle(style), strokeWidth);
            var rect = new SKRect(Px(x), Px(y), Px(x) + w, Px(y) + h);
            float r = Px(radius);

            if (r <= 0f) _canvas.DrawRect(rect, paint);
            else _canvas.DrawRoundRect(rect, r, r, paint);

            return this;
        }

        /// <summary>EN: Draws a polygon from points. ES: Dibuja un polígono a partir de puntos.</summary>
        public FluentDrawContext Polygon(ReadOnlySpan<PointF> points, string color,
            FluentShapeStyle style = FluentShapeStyle.Fill, float strokeWidth = 1f)
            => Polygon(points, Parse(color), style, strokeWidth);

        /// <summary>EN: Draws a polygon from points. ES: Dibuja un polígono a partir de puntos.</summary>
        public FluentDrawContext Polygon(ReadOnlySpan<PointF> points, SKColor color,
            FluentShapeStyle style = FluentShapeStyle.Fill, float strokeWidth = 1f)
        {
            if (points.Length < 3) return this;

            using var builder = new SKPathBuilder();
            builder.MoveTo(Px(points[0].X), Px(points[0].Y));
            for (int i = 1; i < points.Length; i++)
                builder.LineTo(Px(points[i].X), Px(points[i].Y));
            builder.Close();

            using var path = builder.Detach();
            var paint = TakePaint(color, ToPaintStyle(style), strokeWidth);
            _canvas.DrawPath(path, paint);
            return this;
        }

        /// <summary>EN: Draws a polyline (open path). ES: Dibuja una polilínea (trazo abierto).</summary>
        public FluentDrawContext Polyline(ReadOnlySpan<PointF> points, string color, float thickness = 1f)
            => Polyline(points, Parse(color), thickness);

        /// <summary>EN: Draws a polyline (open path). ES: Dibuja una polilínea (trazo abierto).</summary>
        public FluentDrawContext Polyline(ReadOnlySpan<PointF> points, SKColor color, float thickness = 1f)
        {
            if (points.Length < 2) return this;

            var pts = new SKPoint[points.Length];
            for (int i = 0; i < points.Length; i++)
                pts[i] = new SKPoint(Px(points[i].X), Px(points[i].Y));

            var paint = TakePaint(color, SKPaintStyle.Stroke, thickness);
            _canvas.DrawPoints(SKPointMode.Polygon, pts, paint);
            return this;
        }

        /// <summary>
        /// EN: Draws an arc. Angles are in degrees, clockwise from 3 o'clock.
        /// ES: Dibuja un arco. Ángulos en grados, sentido horario desde las 3 en punto.
        /// </summary>
        public FluentDrawContext Arc(float x, float y, float width, float height,
            float startAngle, float sweepAngle, string color, float thickness = 1f, bool useCenter = false)
            => Arc(x, y, width, height, startAngle, sweepAngle, Parse(color), thickness, useCenter);

        /// <summary>EN: Draws an arc. ES: Dibuja un arco.</summary>
        public FluentDrawContext Arc(float x, float y, float width, float height,
            float startAngle, float sweepAngle, SKColor color, float thickness = 1f, bool useCenter = false)
        {
            float w = Px(width);
            float h = Px(height);
            if (w <= 0f || h <= 0f) return this;

            var paint = TakePaint(color, useCenter ? SKPaintStyle.Fill : SKPaintStyle.Stroke, thickness);
            var rect = new SKRect(Px(x), Px(y), Px(x) + w, Px(y) + h);
            _canvas.DrawArc(rect, startAngle, sweepAngle, useCenter, paint);
            return this;
        }

        /// <summary>
        /// EN: Draws a single line of text. x/y is the baseline anchor; measure
        /// first with <see cref="MeasureText"/> if you need the text box.
        /// ES: Dibuja una línea de texto. x/y es el anclaje de la línea base;
        /// mide antes con <see cref="MeasureText"/> si necesitas el rectángulo.
        /// </summary>
        public FluentDrawContext Text(string? text, float x, float y, string color,
            float size = 14f, bool bold = false, string family = "Segoe UI",
            SKTextAlign align = SKTextAlign.Left)
            => Text(text, x, y, Parse(color), size, bold, family, align);

        /// <summary>EN: Draws a single line of text. ES: Dibuja una línea de texto.</summary>
        public FluentDrawContext Text(string? text, float x, float y, SKColor color,
            float size = 14f, bool bold = false, string family = "Segoe UI",
            SKTextAlign align = SKTextAlign.Left)
        {
            if (string.IsNullOrEmpty(text)) return this;

            var paint = TakePaint(color, SKPaintStyle.Fill, 1f);
            var font = TakeFont(size, bold, family);
            _canvas.DrawText(text!, Px(x), Px(y), align, font, paint);
            return this;
        }

        /// <summary>
        /// EN: Measures text with the same font pipeline used by the Text helpers.
        /// Returns the width in DIPs. ES: Mide texto con la misma fuente que los
        /// helpers de texto. Devuelve el ancho en DIPs.
        /// </summary>
        public float MeasureText(string? text, float size = 14f, bool bold = false, string family = "Segoe UI")
        {
            if (string.IsNullOrEmpty(text)) return 0f;
            var font = TakeFont(size, bold, family);
            return font.MeasureText(text!) / _density;
        }

        // =====================================================================
        // COLOR
        // =====================================================================

        /// <summary>
        /// EN: Strict hex parser. Accepts #RGB, #RGBA, #RRGGBB and #AARRGGBB
        /// (same order used by the Fluent API). Throws with the offending value.
        /// ES: Parser hexadecimal estricto. Acepta #RGB, #RGBA, #RRGGBB y
        /// #AARRGGBB (mismo orden que la Fluent API). Lanza con el valor ofensor.
        /// </summary>
        public static SKColor Parse(string? hex)
        {
            if (string.IsNullOrWhiteSpace(hex))
                throw new FormatException("Color hexadecimal vacío. Formatos: #RGB, #RGBA, #RRGGBB, #AARRGGBB.");

            var cache = _colorCache ??= new Dictionary<string, SKColor>(StringComparer.Ordinal);
            if (cache.TryGetValue(hex!, out SKColor cached))
                return cached;

            string value = hex!.Trim();
            if (value.Length > 0 && value[0] == '#') value = value.Substring(1);

            if (!IsHex(value))
                throw new FormatException($"Color hexadecimal inválido: '{hex}'. Formatos: #RGB, #RGBA, #RRGGBB, #AARRGGBB.");

            byte a = 255, r, g, b;
            switch (value.Length)
            {
                case 3:
                    r = Nibble(value[0]); g = Nibble(value[1]); b = Nibble(value[2]);
                    break;
                case 4:
                    a = Nibble(value[0]); r = Nibble(value[1]); g = Nibble(value[2]); b = Nibble(value[3]);
                    break;
                case 6:
                    r = Byte(value, 0); g = Byte(value, 2); b = Byte(value, 4);
                    break;
                case 8:
                    a = Byte(value, 0); r = Byte(value, 2); g = Byte(value, 4); b = Byte(value, 6);
                    break;
                default:
                    throw new FormatException($"Color hexadecimal inválido: '{hex}'. Longitud no soportada ({value.Length}). Usa #RGB, #RGBA, #RRGGBB o #AARRGGBB.");
            }

            var color = new SKColor(r, g, b, a);

            // Techo de memoria: si el usuario genera colores dinámicos sin
            // límite, vaciamos en vez de crecer sin control.
            if (cache.Count >= ColorCacheLimit) cache.Clear();
            cache[hex!] = color;

            return color;
        }

        /// <summary>EN: Converts a System.Drawing.Color. ES: Convierte un System.Drawing.Color.</summary>
        public static SKColor Parse(Color color)
            => new SKColor(color.R, color.G, color.B, color.A);

        private static bool IsHex(string value)
        {
            for (int i = 0; i < value.Length; i++)
            {
                char c = value[i];
                bool ok = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');
                if (!ok) return false;
            }
            return value.Length > 0;
        }

        private static byte Nibble(char c)
        {
            int v = c <= '9' ? c - '0' : (c | 0x20) - 'a' + 10;
            return (byte)(v * 17);
        }

        private static byte Byte(string value, int index)
            => Convert.ToByte(value.Substring(index, 2), 16);

        // =====================================================================
        // INTERNOS
        // =====================================================================

        private SKPaint TakePaint(SKColor color, SKPaintStyle style, float strokeWidthDip)
        {
            var paint = _paint ??= new SKPaint();
            paint.Reset();
            paint.IsAntialias = true;
            paint.Color = color;
            paint.Style = style;

            if (style != SKPaintStyle.Fill)
                paint.StrokeWidth = MathF.Max(0.01f, Px(strokeWidthDip));
            else
                paint.StrokeWidth = 0f;

            return paint;
        }

        private SKFont TakeFont(float sizeDip, bool bold, string family)
        {
            var font = _font ??= new SKFont();

            // Misma receta que el texto del motor: AA en grises, tamaño físico
            // entero y baseline anclada al píxel para que no se vea borroso.
            font.Edging = SKFontEdging.Antialias;
            font.Subpixel = false;
            font.BaselineSnap = true;
            font.Hinting = SKFontHinting.Full;
            font.Size = MathF.Max(1f, MathF.Round(Px(sizeDip)));
            font.Typeface = ModernControlBase.GetOrCreateTypeface(
                string.IsNullOrWhiteSpace(family) ? "Segoe UI" : family, bold, italic: false);

            return font;
        }

        private static SKPaintStyle ToPaintStyle(FluentShapeStyle style) => style switch
        {
            FluentShapeStyle.Stroke => SKPaintStyle.Stroke,
            FluentShapeStyle.FillAndStroke => SKPaintStyle.StrokeAndFill,
            _ => SKPaintStyle.Fill
        };
    }
}
