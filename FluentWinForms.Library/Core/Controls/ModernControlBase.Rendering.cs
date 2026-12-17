#nullable enable
#pragma warning disable CA1416 // Silencia advertencias de compatibilidad de System.Drawing en .NET 6+
using System;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using SkiaSharp;
using SkiaSharp.Views.Desktop;

namespace FluentWinForms.Core
{
    public abstract partial class ModernControlBase
    {
        private SKPath? _cachedClipPath;
        private SKPath? _cachedFillPath;
        private SKRect _lastFillRect;
        private float _lastFillInnerRadius = -1f;

        private const float CornerEpsilon = 0.01f;

        // Reutilizados para las esquinas por lado: el render corre en el hilo
        // UI y estas llamadas no se anidan, así que no hace falta allocar por
        // frame (SKRoundRect + SKPoint[4] en fondo, borde y glow acrílico).
        private readonly SKRoundRect _sharedRoundRect = new();
        private readonly SKPoint[] _sharedCornerPoints = new SKPoint[4];

        private static bool SameCorners(in CornerRadii a, in CornerRadii b) =>
            MathF.Abs(a.TopLeft - b.TopLeft) <= CornerEpsilon &&
            MathF.Abs(a.TopRight - b.TopRight) <= CornerEpsilon &&
            MathF.Abs(a.BottomRight - b.BottomRight) <= CornerEpsilon &&
            MathF.Abs(a.BottomLeft - b.BottomLeft) <= CornerEpsilon;

        private static float SafeCorner(float value) =>
            float.IsFinite(value) ? MathF.Max(0f, value) : 0f;

        private static CornerRadii ClampCorners(in CornerRadii c) =>
            new(SafeCorner(c.TopLeft),
                SafeCorner(c.TopRight),
                SafeCorner(c.BottomRight),
                SafeCorner(c.BottomLeft));

        private static bool HasAnyCorner(in CornerRadii c) =>
            c.TopLeft > CornerEpsilon || c.TopRight > CornerEpsilon ||
            c.BottomRight > CornerEpsilon || c.BottomLeft > CornerEpsilon;

        private static bool IsUniformCorners(in CornerRadii c) =>
            MathF.Abs(c.TopLeft - c.TopRight) <= CornerEpsilon &&
            MathF.Abs(c.TopLeft - c.BottomRight) <= CornerEpsilon &&
            MathF.Abs(c.TopLeft - c.BottomLeft) <= CornerEpsilon;

        private static CornerRadii InsetCorners(in CornerRadii c, float amount) =>
            new(Math.Max(0f, c.TopLeft - amount),
                Math.Max(0f, c.TopRight - amount),
                Math.Max(0f, c.BottomRight - amount),
                Math.Max(0f, c.BottomLeft - amount));

        private static SKRect InsetRect(SKRect r, float amount) =>
            new(r.Left + amount, r.Top + amount, r.Right - amount, r.Bottom - amount);

        private void SetSharedRoundRect(SKRect rect, in CornerRadii c)
        {
            _sharedCornerPoints[0] = new SKPoint(c.TopLeft, c.TopLeft);
            _sharedCornerPoints[1] = new SKPoint(c.TopRight, c.TopRight);
            _sharedCornerPoints[2] = new SKPoint(c.BottomRight, c.BottomRight);
            _sharedCornerPoints[3] = new SKPoint(c.BottomLeft, c.BottomLeft);
            _sharedRoundRect.SetRectRadii(rect, _sharedCornerPoints);
        }

        private void AddNodeRoundRect(SKPathBuilder builder, SKRect rect, in CornerRadii corners)
        {
            CornerRadii c = ClampCorners(corners);
            if (!HasAnyCorner(c))
            {
                builder.AddRect(rect, SKPathDirection.Clockwise);
                return;
            }

            if (IsUniformCorners(c))
            {
                builder.AddRoundRect(rect, c.TopLeft, c.TopLeft, SKPathDirection.Clockwise);
                return;
            }

            SetSharedRoundRect(rect, c);
            builder.AddRoundRect(_sharedRoundRect, SKPathDirection.Clockwise);
        }

        private void DrawNodeRoundRect(SKCanvas canvas, SKRect rect, in CornerRadii corners, SKPaint paint)
        {
            CornerRadii c = ClampCorners(corners);
            if (!HasAnyCorner(c))
            {
                canvas.DrawRect(rect, paint);
                return;
            }

            if (IsUniformCorners(c))
            {
                canvas.DrawRoundRect(rect, c.TopLeft, c.TopLeft, paint);
                return;
            }

            SetSharedRoundRect(rect, c);
            canvas.DrawRoundRect(_sharedRoundRect, paint);
        }

        /// <summary>
        /// Puntos de un gradiente lineal con ángulo CSS (0 = abajo→arriba,
        /// 90 = izquierda→derecha, 135 = diagonal superior-izquierda→inferior-derecha).
        /// </summary>
        private static void GetGradientPoints(SKRect rect, float angle, out SKPoint start, out SKPoint end)
        {
            if (!float.IsFinite(angle)) angle = 0f;

            float rad = angle * (MathF.PI / 180f);
            float dirX = MathF.Sin(rad);
            float dirY = -MathF.Cos(rad);

            // Longitud de la línea de gradiente según CSS Images: la diagonal
            // del rect no es la métrica correcta. Con |W·sin|+|H·cos| los
            // stops 0 y 1 caen exactamente en las esquinas de la dirección.
            float length = MathF.Max(1f,
                MathF.Abs(rect.Width * dirX) + MathF.Abs(rect.Height * dirY));

            float cx = rect.MidX;
            float cy = rect.MidY;
            float halfX = dirX * length / 2f;
            float halfY = dirY * length / 2f;

            start = new SKPoint(cx - halfX, cy - halfY);
            end = new SKPoint(cx + halfX, cy + halfY);
        }

        /// <summary>
        /// Nearest (el valor por defecto de SkiaSharp) solo sirve para blits 1:1.
        /// Para escalar se usa lineal al ampliar y Mitchell al reducir.
        /// </summary>
        private static SKSamplingOptions GetContentImageSampling(SKImage image, SKRect dest)
        {
            if (dest.Width <= 0f || dest.Height <= 0f || image.Width <= 0 || image.Height <= 0)
                return SKSamplingOptions.Default;

            if (dest.Width < image.Width - 0.5f || dest.Height < image.Height - 0.5f)
                return new SKSamplingOptions(SKCubicResampler.Mitchell);

            return new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None);
        }

        /// <summary>
        /// Canal RGB cuantizado a pasos de 8. El tinte cambia cada frame
        /// durante una transición; cuantizarlo reduce la creación del filtro
        /// nativo a uno cada 2-3 frames.
        /// </summary>
        internal static byte QuantizeTintChannel(byte value)
        {
            int q = (value + 4) & ~7;
            return (byte)Math.Min(255, q);
        }

        /// <summary>
        /// Alfa cuantizado sin colapsar tintes casi transparentes: redondear
        /// un alfa 1-3 a 0 haría desaparecer la sombra de golpe. El suelo solo
        /// aplica al alfa, no a RGB (un negro casi puro debe seguir negro).
        /// </summary>
        internal static byte QuantizeTintAlpha(byte value)
        {
            if (value == 0) return 0;
            return (byte)Math.Max(8, (int)QuantizeTintChannel(value));
        }

        /// <summary>
        /// Filtro de tinte compartido por el canvas del control y el overlay
        /// del glow: ambos dibujan la misma máscara blanca con el mismo color
        /// efectivo, así el halo es continuo en el borde del HWND. Solo se usa
        /// desde el hilo UI y de forma secuencial (paint del control y paint
        /// del overlay), por eso compartir el filtro cacheado es seguro.
        /// </summary>
        internal static SKColorFilter EnsureShadowTintFilter(RenderNode node, Color tint)
        {
            Color quantized = Color.FromArgb(
                QuantizeTintAlpha(tint.A),
                QuantizeTintChannel(tint.R),
                QuantizeTintChannel(tint.G),
                QuantizeTintChannel(tint.B));

            if (node._cachedShadowTintFilter == null || node._lastShadowTint != quantized)
            {
                node._cachedShadowTintFilter?.Dispose();
                node._cachedShadowTintFilter = SKColorFilter.CreateBlendMode(
                    new SKColor(quantized.R, quantized.G, quantized.B, quantized.A),
                    SKBlendMode.SrcIn);
                node._lastShadowTint = quantized;
            }
            return node._cachedShadowTintFilter;
        }

        // RUTA MAESTRA DE DIBUJADO
        protected override void OnPaint(PaintEventArgs e)
        {
            if (Width <= 0 || Height <= 0) return;

            // Skia es el ÚNICO motor de render (sin fallback GDI). Si los
            // buffers no existen todavía, se intenta reconstruirlos (debounce
            // de 500 ms) y se programa un repintado de recuperación: un fallo
            // transitorio no degrada el control a un motor GDI feo ni lo deja
            // vacío para siempre. En el diseñador no se pinta ni se reintenta.
            if (!_isRenderable || _presentationBitmap == null || _skCanvas == null || _skBitmap == null)
            {
                if (!DesignMode)
                {
                    RebuildCanvas();
                    RetryPaintSoon();
                }
                return;
            }

            if (Parent != null)
            {
                var state = e.Graphics.Save();
                e.Graphics.TranslateTransform(-Left, -Top);
                using (var pe = new PaintEventArgs(e.Graphics, Parent.ClientRectangle))
                    InvokePaintBackground(Parent, pe);

                e.Graphics.Restore(state);
            }

            // ==========================================
            // 🔥 INTELIGENCIA ESPACIAL (ZONA SEGURA AAA)
            // ==========================================
            float maxBorder = Math.Max(BorderThickness, FocusThickness);
            float maxShadowSpace = UseShadow ? S(ShadowBlur) : 0;

            // El margen maestro NUNCA cambia en tiempo real, evitando recortes y brincos visuales.
            float margin = maxShadowSpace + S(maxBorder / 2f);

            // El borde activo sí se actualiza para dibujar correctamente
            float activeBorder = S(IsFocusedControl ? FocusThickness : BorderThickness);
            var contentRectF = new RectangleF(margin, margin, Width - (margin * 2), Height - (margin * 2));

            contentRectF.Inflate(-(activeBorder / 2f), -(activeBorder / 2f));
            var paddedRectF = new RectangleF(contentRectF.Left + S(Padding.Left), contentRectF.Top + S(Padding.Top), contentRectF.Width - S(Padding.Horizontal), contentRectF.Height - S(Padding.Vertical));

            var shadowRectSK = new SKRect(margin, margin, Width - margin, Height - margin);
            var contentRectSK = shadowRectSK; contentRectSK.Inflate(-(activeBorder / 2f), -(activeBorder / 2f));
            var paddedRectSK = new SKRect(contentRectSK.Left + S(Padding.Left), contentRectSK.Top + S(Padding.Top), contentRectSK.Right - S(Padding.Right), contentRectSK.Bottom - S(Padding.Bottom));

            // Skia SIEMPRE (sin motor GDI alternativo). El try/catch solo
            // protege al hilo UI: un fallo se registra, el canvas se restaura
            // a su estado inicial y se programa un repintado de recuperación.
            // NUNCA se cambia de motor.
            try
            {
                int saveCount = _skCanvas!.SaveCount;
                try
                {
                    _skCanvas.Clear(SKColors.Transparent);
                    _skCanvas.Save();
                    // =========================================================
                    // 🔥 EL ANCLA MÓVIL: Centrado automático + Traslación CSS
                    // =========================================================
                    if (!_logicalBounds.IsEmpty)
                    {
                        float ox = _logicalBounds.X - this.Left;
                        float oy = _logicalBounds.Y - this.Top;
                        _skCanvas.Translate(ox + this.TranslateX, oy + this.TranslateY);
                    }

                    _sharedPaint ??= new SKPaint { IsAntialias = true };
                    _sharedPath ??= new SKPath();

                    // 🔥 INYECCIÓN: Si hay un VisualNode, dibujamos el árbol Fluent
                    if (_visualNode != null)
                    {
                        RenderNodeTree(_skCanvas, _visualNode);

                        // Capa final de la clase: permite combinar el árbol
                        // declarativo con dibujo propio (gauge + nodos, etc.).
                        if (_cachedClipPath == null) UpdateCachedClipPath();
                        if (_cachedClipPath != null)
                        {
                            _skCanvas.Save();
                            _skCanvas.ClipPath(_cachedClipPath, SKClipOperation.Intersect, true);
                            PaintSkia(_skCanvas, contentRectSK, paddedRectSK);
                            _skCanvas.Restore();
                        }
                    }
                    else
                    {
                        float cx = Width / 2f; float cy = Height / 2f;
                        _skCanvas.Translate(cx, cy);
                        if (_animatedRotation != 0) _skCanvas.RotateDegrees(_animatedRotation);
                        if (_animatedScale != 1.0f) _skCanvas.Scale(ScaleX * _animatedScale, ScaleY * _animatedScale);
                        _skCanvas.Translate(-cx, -cy);

                        if (_cachedClipPath == null) UpdateCachedClipPath();

                        foreach (var layer in GetRenderOrder())
                        {
                            switch (layer)
                            {
                                case RenderLayer.Background:
                                    DrawBaseEngine(_skCanvas, shadowRectSK, activeBorder);
                                    break;
                                case RenderLayer.Image:
                                    if (_cachedClipPath != null)
                                    {
                                        _skCanvas.Save();
                                        _skCanvas.ClipPath(_cachedClipPath, SKClipOperation.Intersect, true);
                                        DrawSkiaImage(_skCanvas, contentRectSK);
                                        _skCanvas.Restore();
                                    }
                                    break;
                                case RenderLayer.Ripple:
                                    if (_isRippling && Enabled) DrawRipple(_skCanvas);
                                    break;
                                case RenderLayer.Content:
                                case RenderLayer.Overlay:
                                    if (_cachedClipPath != null)
                                    {
                                        _skCanvas.Save();
                                        _skCanvas.ClipPath(_cachedClipPath, SKClipOperation.Intersect, true);
                                        PaintSkia(_skCanvas, contentRectSK, paddedRectSK);
                                        _skCanvas.Restore();

                                    }
                                    break;
                            }
                        }
                    }

                    _skCanvas.Restore();



                    // 🔥 CRUCIAL: Obligar a Skia a mandar sus pixeles a la memoria RAM
                    _skCanvas.Flush();
                }
                finally
                {
                    // Un fallo a mitad no deja saves/transform/clip colgados
                    // para el siguiente paint: se vuelve al estado inicial.
                    _skCanvas.RestoreToCount(saveCount);
                }

                e.Graphics.CompositingMode = CompositingMode.SourceOver;
                e.Graphics.CompositingQuality = CompositingQuality.HighSpeed;
                e.Graphics.InterpolationMode = InterpolationMode.Low;

                // Presentación zero-copy de los píxeles de Skia (blit 1:1,
                // sin dibujo GDI): es el único punto de contacto con el
                // paint de WinForms, requerido por la arquitectura HWND.
                if (_presentationBitmap != null)
                {
                    e.Graphics.DrawImageUnscaled(_presentationBitmap, 0, 0);
                }

                // Paint exitoso: cancela un reintento pendiente para no
                // provocar un repintado sobrante a los 500 ms.
                _paintRetryTimer?.Stop();
            }
            catch (Exception ex)
            {
                // Sin fallback GDI: un fallo se registra y se programa un
                // repintado de recuperación (con backoff para evitar el bucle
                // infinito de paints). Nunca se cambia de motor ni se dibuja
                // el error con GDI.
                Trace.TraceError($"[ModernForms] Fallo SkiaRender (se reintentará): {ex}");
                RetryPaintSoon();
            }
        }

        private System.Windows.Forms.Timer? _paintRetryTimer;

        /// <summary>
        /// Programa un repintado de recuperación a 500 ms tras un fallo de Skia
        /// (coalescido por control). Si el fallo persiste, cada paint fallido
        /// re-arma el timer: la cadena de reintentos continúa sin bucle
        /// caliente y sin dejar el control transparente para siempre.
        /// </summary>
        private void RetryPaintSoon()
        {
            if (_paintRetryTimer == null)
            {
                _paintRetryTimer = new System.Windows.Forms.Timer { Interval = 500 };
                _paintRetryTimer.Tick += (s, e) =>
                {
                    (s as System.Windows.Forms.Timer)?.Stop();
                    if (!IsDisposed && IsHandleCreated) Invalidate();
                };
            }
            _paintRetryTimer.Stop();
            _paintRetryTimer.Start();
        }

        /// <summary>
        /// Dibuja el delegado propio del nodo con un canvas local: trasladado al
        /// origen del nodo y recortado a su rect. Un fallo del delegado se
        /// registra y no interrumpe el resto del árbol.
        /// </summary>
        private void DrawNodeCustom(SKCanvas canvas, RenderNode node, SKRect rect)
        {
            var draw = node.DrawAction;
            if (draw == null) return;

            var ctx = new FluentDrawContext(
                canvas,
                rect.Width,
                rect.Height,
                _dpiScale,
                node.IsHovered,
                node.IsPressed,
                IsFocusedControl,
                Enabled && node.Enabled);

            canvas.Save();
            try
            {
                canvas.Translate(rect.Left, rect.Top);
                canvas.ClipRect(new SKRect(0, 0, rect.Width, rect.Height), SKClipOperation.Intersect, true);
                draw(ctx);
            }
            catch (Exception ex)
            {
                Trace.TraceError($"[ModernControl API] Error en DrawAction: {ex.Message}");
            }
            finally
            {
                canvas.Restore();
            }
        }

        // 🔥 FIX DEBILIDAD 1: Renderizado Interpolado (Suavizado de estados)
        private void RenderNodeTree(SKCanvas canvas, RenderNode node)
        {
            if (!node.IsVisible) return;

            canvas.Save();

            // 1. BASES DEL NODO
            BackgroundData bg = node.Background;
            BorderData bd = node.Border;
            ShadowData sh = node.Shadow;
            float currentOpacity = node.Opacity;
            float targetScaleX = node.ScaleX;
            float targetScaleY = node.ScaleY;
            Color currentTextColor = node.Content.TextColor; // 
            Color currentIconColor = node.SvgTintColor;       // 🆕
            float currentTransX = node.TranslateX;        // 
            float currentTransY = node.TranslateY;        // 
            CornerRadii corners = ClampCorners(node.Corners);

            // 2. INTERPOLACIÓN (LERP) PARA HOVER (Transición Suave)
            if (node.HoverProgress > 0)
            {
                // 🔥 Se usa la fisica que el desarrollador haya elegido para el Hover, haciendo que la transición sea más fluida y personalizada
                float e = Easing.Calculate(node.Easing, node.HoverProgress);

                if (node.HoverState.Background.HasValue)
                {
                    bg.Color1 = LerpColor(bg.Color1, node.HoverState.Background.Value.Color1, e);
                    bg.Color2 = LerpColor(bg.Color2, node.HoverState.Background.Value.Color2, e);
                    if (node.HoverState.Background.Value.IsGradient)
                    {
                        bg.IsGradient = true;
                        bg.GradientAngle += (node.HoverState.Background.Value.GradientAngle - bg.GradientAngle) * e;
                    }
                }
                if (node.HoverState.Border.HasValue) bd.NormalColor = LerpColor(bd.NormalColor, node.HoverState.Border.Value.NormalColor, e);
                if (node.HoverState.Opacity.HasValue) currentOpacity += (node.HoverState.Opacity.Value - currentOpacity) * e;
                if (node.HoverState.Scale.HasValue)
                {
                    targetScaleX += (node.HoverState.Scale.Value - targetScaleX) * e;
                    targetScaleY += (node.HoverState.Scale.Value - targetScaleY) * e;
                }
                if (node.HoverState.TextColor.HasValue)
                    currentTextColor = LerpColor(currentTextColor, node.HoverState.TextColor.Value, e); // 🆕
                if (node.HoverState.IconColor.HasValue)
                    currentIconColor = LerpColor(currentIconColor, node.HoverState.IconColor.Value, e); // 🆕
                if (node.HoverState.TranslateX.HasValue)
                    currentTransX += (node.HoverState.TranslateX.Value - currentTransX) * e;           // 🆕
                if (node.HoverState.TranslateY.HasValue)
                    currentTransY += (node.HoverState.TranslateY.Value - currentTransY) * e;           // 🆕
            }

            // 3. INTERPOLACIÓN (LERP) PARA PRESS (Transición Suave sobre el Hover)
            if (node.PressProgress > 0)
            {
                // 🔥 Se usa la física elegida
                float e = Easing.Calculate(node.Easing, node.PressProgress);

                if (node.PressState.Background.HasValue)
                {
                    bg.Color1 = LerpColor(bg.Color1, node.PressState.Background.Value.Color1, e);
                    bg.Color2 = LerpColor(bg.Color2, node.PressState.Background.Value.Color2, e);
                    if (node.PressState.Background.Value.IsGradient)
                    {
                        bg.IsGradient = true;
                        bg.GradientAngle += (node.PressState.Background.Value.GradientAngle - bg.GradientAngle) * e;
                    }
                }
                if (node.PressState.Border.HasValue) bd.NormalColor = LerpColor(bd.NormalColor, node.PressState.Border.Value.NormalColor, e);
                if (node.PressState.Opacity.HasValue) currentOpacity += (node.PressState.Opacity.Value - currentOpacity) * e;
                if (node.PressState.Scale.HasValue)
                {
                    targetScaleX += (node.PressState.Scale.Value - targetScaleX) * e;
                    targetScaleY += (node.PressState.Scale.Value - targetScaleY) * e;
                }
                if (node.PressState.TextColor.HasValue)
                    currentTextColor = LerpColor(currentTextColor, node.PressState.TextColor.Value, e); // 🆕
                if (node.PressState.IconColor.HasValue)
                    currentIconColor = LerpColor(currentIconColor, node.PressState.IconColor.Value, e); // 🆕
                if (node.PressState.TranslateX.HasValue)
                    currentTransX += (node.PressState.TranslateX.Value - currentTransX) * e;            // 🆕
                if (node.PressState.TranslateY.HasValue)
                    currentTransY += (node.PressState.TranslateY.Value - currentTransY) * e;            // 🆕
            }
            // 3b. ESTADO DISABLED — sin lerp, instantáneo
            if (!node.Enabled)
            {
                if (node.DisabledState.Background.HasValue) { bg = node.DisabledState.Background.Value; }
                if (node.DisabledState.Border.HasValue) bd.NormalColor = node.DisabledState.Border.Value.NormalColor;
                if (node.DisabledState.Opacity.HasValue) currentOpacity = node.DisabledState.Opacity.Value;
                if (node.DisabledState.TextColor.HasValue) currentTextColor = node.DisabledState.TextColor.Value;
                if (node.DisabledState.IconColor.HasValue) currentIconColor = node.DisabledState.IconColor.Value;
                if (node.DisabledState.Scale.HasValue) { targetScaleX = node.DisabledState.Scale.Value; targetScaleY = node.DisabledState.Scale.Value; }
            }
            // 4. TRANSFORMACIONES (Traslación, Rotación y Escala)
            // 4.0 Translate del nodo: mueve el elemento en world-space, como CSS
            if (currentTransX != 0f || currentTransY != 0f)
                canvas.Translate(currentTransX, currentTransY); // 🆕 usa la versión interpolada

            float cx = node.Layout.Left + (node.Layout.Width * node.TransformOrigin.X);
            float cy = node.Layout.Top + (node.Layout.Height * node.TransformOrigin.Y);

            canvas.Translate(cx, cy);
            if (node.Rotation != 0) canvas.RotateDegrees(node.Rotation);
            if (targetScaleX != 1.0f || targetScaleY != 1.0f) canvas.Scale(targetScaleX, targetScaleY);
            canvas.Translate(-cx, -cy);

            // =========================================================
            // 🔥 INYECCIÓN: EL EFECTO SWEEP (Capa 3 - Skia Render)
            // =========================================================
            if (node.Sweep.IsEnabled && node.HoverProgress > 0)
            {
                // Calculamos el radio máximo para que cubra todo el control
                float maxRadius = (float)Math.Sqrt(node.Layout.Width * node.Layout.Width + node.Layout.Height * node.Layout.Height) * 1.1f;

                // top: 100%, left: 100% (Esquina inferior derecha)
                float startX = node.Layout.Width + (maxRadius / 2f);
                float startY = node.Layout.Height + (maxRadius / 2f);

                // Centro final
                float endX = node.Layout.Width / 2f;
                float endY = node.Layout.Height / 2f;

                // Interpolación basada en tu HoverProgress (0.0 a 1.0)
                float currX = startX + (endX - startX) * node.HoverProgress;
                float currY = startY + (endY - startY) * node.HoverProgress;

                // CSS: overflow: hidden (Clip) — path cacheado por nodo
                SKRect sweepRect = new SKRect(0, 0, node.Layout.Width, node.Layout.Height);
                if (node._cachedSweepClip == null ||
                    node._lastSweepClipRect != sweepRect ||
                    !SameCorners(node._lastSweepClipCorners, corners))
                {
                    using var clipPathBuilder = new SKPathBuilder();
                    AddNodeRoundRect(clipPathBuilder, sweepRect, corners);
                    node._cachedSweepClip?.Dispose();
                    node._cachedSweepClip = clipPathBuilder.Detach();
                    node._lastSweepClipRect = sweepRect;
                    node._lastSweepClipCorners = corners;
                }

                canvas.Save();
                canvas.ClipPath(node._cachedSweepClip, SKClipOperation.Intersect, true);

                // Dibujar el pseudo-elemento ::before (Sweep) — paint reusado, solo se actualiza el color (sin alloc)
                node._cachedSweepPaint ??= new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill };
                node._cachedSweepPaint.Color = node.Sweep.ThemeColor.ToSKColor();
                canvas.DrawCircle(currX, currY, maxRadius, node._cachedSweepPaint);

                canvas.Restore();
            }

            // 5. OPACIDAD — paint reusado, solo se actualiza el alpha (sin alloc por frame)
            if (currentOpacity < 1.0f)
            {
                byte alpha = (byte)Math.Max(0, Math.Min(255, currentOpacity * 255f));
                node._cachedOpacityPaint ??= new SKPaint();
                node._cachedOpacityPaint.Color = SKColors.White.WithAlpha(alpha);
                canvas.SaveLayer(node._cachedOpacityPaint);
            }

            var rect = new SKRect(node.Layout.Left, node.Layout.Top, node.Layout.Right, node.Layout.Bottom);
            _sharedPaint ??= new SKPaint();

            // 6. SOMBRA — máscara blanca horneada UNA VEZ (radio/offset/tamaño).
            // El color del estado se aplica al dibujar: hover/press interpolan
            // el tinte por frame sin rehornear el blur ni saltar al 50 %.
            Color shadowTint = ResolveShadowColor(node);
            if (sh.Radius > 0 && shadowTint.A > 0)
            {
                bool filterDirty = node._cachedShadowFilter == null ||
                    node._lastShadowRadius != sh.Radius ||
                    node._lastShadowDpiScale != _dpiScale ||
                    node._lastShadowOffsetX != sh.OffsetX ||
                    node._lastShadowOffsetY != sh.OffsetY;

                if (filterDirty)
                {
                    node._cachedShadowFilter?.Dispose();
                    // DropShadowOnly: solo el halo (sin la silueta). CreateDropShadow
                    // incluye la forma y dejaría una silueta negra visible en
                    // controles transparentes/glass. El fade continuo lo da
                    // edgePad=0 (sin margen del HWND) + este filtro.
                    node._cachedShadowFilter = SKImageFilter.CreateDropShadowOnly(
                            S(sh.OffsetX), S(sh.OffsetY), S(sh.Radius) / 2f, S(sh.Radius) / 2f, SKColors.White);
                    node._lastShadowRadius = sh.Radius;
                    node._lastShadowDpiScale = _dpiScale;
                    node._lastShadowOffsetX = sh.OffsetX;
                    node._lastShadowOffsetY = sh.OffsetY;
                }

                // El bake se repite si el filtro cambió O si cambió tamaño/esquina del botón (raro, no por frame)
                if (filterDirty || node._cachedShadowImage == null ||
                    node._lastShadowRectWidth != rect.Width ||
                    node._lastShadowRectHeight != rect.Height ||
                    !SameCorners(node._lastShadowCorners, corners))
                {
                    float shadowSpread = S(sh.Radius) * 2f; // margen generoso: cubre los ~3 sigma reales del blur (sigma = S(Radius)/2)
                    float padLeft = shadowSpread + Math.Max(0f, -S(sh.OffsetX));
                    float padRight = shadowSpread + Math.Max(0f, S(sh.OffsetX));
                    float padTop = shadowSpread + Math.Max(0f, -S(sh.OffsetY));
                    float padBottom = shadowSpread + Math.Max(0f, S(sh.OffsetY));

                    int imgW = Math.Max(1, (int)Math.Ceiling(rect.Width + padLeft + padRight));
                    int imgH = Math.Max(1, (int)Math.Ceiling(rect.Height + padTop + padBottom));

                    using (var bakeSurface = SKSurface.Create(new SKImageInfo(imgW, imgH, SKColorType.Bgra8888, SKAlphaType.Premul)))
                    {
                        var bakeCanvas = bakeSurface.Canvas;
                        bakeCanvas.Clear(SKColors.Transparent);

                        using (var bakePaint = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Fill, Color = SKColors.White, ImageFilter = node._cachedShadowFilter })
                        {
                            var bakeRect = new SKRect(padLeft, padTop, padLeft + rect.Width, padTop + rect.Height);
                            DrawNodeRoundRect(bakeCanvas, bakeRect, corners, bakePaint);
                        }

                        node._cachedShadowImage?.Dispose();
                        node._cachedShadowImage = bakeSurface.Snapshot();
                    }

                    node._lastShadowRectWidth = rect.Width;
                    node._lastShadowRectHeight = rect.Height;
                    node._lastShadowCorners = corners;
                    node._lastShadowImagePadLeft = padLeft;
                    node._lastShadowImagePadTop = padTop;

                    if (ReferenceEquals(node, _visualNode) && UsesSkiaGlowOverlay)
                        NotifyGlowOverlay();
                }
                // La sombra de la raíz se dibuja SIEMPRE en el canvas del
                // control, aunque el overlay esté activo. El canvas recorta la
                // parte que cae fuera del HWND y el overlay pinta esa parte por
                // detrás: las dos copias se encuentran en el borde del HWND y
                // el halo queda continuo. Sin esto, el fondo opaco del HWND
                // (badge/translate) tapaba el halo del overlay y dejaba el
                // "marco" rectangular con hueco en el borde superior.
                if (node._cachedShadowImage != null)
                {
                    node._cachedShadowPaint ??= new SKPaint { IsAntialias = true };
                    try
                    {
                        node._cachedShadowPaint.ColorFilter = EnsureShadowTintFilter(node, shadowTint);
                        canvas.DrawImage(node._cachedShadowImage,
                            rect.Left - node._lastShadowImagePadLeft,
                            rect.Top - node._lastShadowImagePadTop,
                            new SKSamplingOptions(SKFilterMode.Linear),
                            node._cachedShadowPaint);
                    }
                    finally
                    {
                        // Nunca dejar el paint apuntando a un filtro que un
                        // bake posterior puede disponer.
                        node._cachedShadowPaint.ColorFilter = null;
                    }
                }
            }
            // 🔥 INYECCIÓN 2: CRISTAL ÓPTICO — ZERO-ALLOC: paints/clip cacheados por nodo
            if (node.Acrylic.IsEnabled)
            {
                canvas.Save();

                // 1. Clip cacheado — solo se reconstruye si cambia tamaño o radio
                if (HasAnyCorner(corners))
                {
                    if (node._cachedAcrylicClipPath == null || node._lastAcrylicRect != rect || !SameCorners(node._lastAcrylicCorners, corners))
                    {
                        node._cachedAcrylicClipPath?.Dispose();
                        using var acrylicClipBuilder = new SKPathBuilder();
                        AddNodeRoundRect(acrylicClipBuilder, rect, corners);
                        node._cachedAcrylicClipPath = acrylicClipBuilder.Detach();
                        node._lastAcrylicRect = rect;
                        node._lastAcrylicCorners = corners;
                    }
                    canvas.ClipPath(node._cachedAcrylicClipPath, SKClipOperation.Intersect, true);
                }
                else
                {
                    canvas.ClipRect(rect, SKClipOperation.Intersect, true);
                }

                // 2. Tinte + Glow cacheados — solo se reconstruyen si cambia el color del tinte
                var tint = node.Acrylic.TintColor;
                if (node._cachedAcrylicTintPaint == null || node._lastAcrylicTintColor != tint)
                {
                    node._cachedAcrylicTintPaint?.Dispose();
                    node._cachedAcrylicTintPaint = new SKPaint
                    {
                        Style = SKPaintStyle.Fill,
                        Color = new SKColor(tint.R, tint.G, tint.B, tint.A),
                        IsAntialias = true
                    };

                    node._cachedAcrylicGlowPaint?.Dispose();
                    node._cachedAcrylicGlowPaint = new SKPaint
                    {
                        Style = SKPaintStyle.Stroke,
                        // Si el cristal es oscuro, brillo blanco sutil. Si es claro, brillo más fuerte.
                        Color = new SKColor(255, 255, 255, (byte)(tint.A > 100 ? 25 : 60)),
                        StrokeWidth = 1.5f,
                        IsAntialias = true
                    };

                    node._lastAcrylicTintColor = tint;
                }
                canvas.DrawRect(rect, node._cachedAcrylicTintPaint);

                // 3. Efecto "Bisel" (Glow Interno) para simular volumen de cristal 3D
                var glowRect = new SKRect(rect.Left + 1, rect.Top + 1, rect.Right - 1, rect.Bottom - 1);
                DrawNodeRoundRect(canvas, glowRect, InsetCorners(corners, 1f), node._cachedAcrylicGlowPaint!);

                canvas.Restore();
            }

            // 🔥 7.  FONDO Y FILTROS CSS — ZERO-ALLOC: filtros cacheados por nodo, se reconstruyen solo si cambian los valores
            _sharedPaint.Reset();
            _sharedPaint.IsAntialias = true;

            bool filtersChanged = node._lastFilterBlur != node.Filters.Blur
                || node._lastFilterGrayscale != node.Filters.Grayscale
                || node._lastFilterBrightness != node.Filters.Brightness
                || node._lastFilterContrast != node.Filters.Contrast;

            if (filtersChanged)
            {
                node._cachedFilterImageFilter?.Dispose();
                node._cachedFilterImageFilter = null;
                node._cachedFilterColorFilterOnly?.Dispose();
                node._cachedFilterColorFilterOnly = null;

                SKImageFilter? blurFilter = null;
                SKColorFilter? colorFilter = null;

                if (node.Filters.Blur > 0)
                {
                    blurFilter = SKImageFilter.CreateBlur(node.Filters.Blur, node.Filters.Blur);
                }

                if (node.Filters.Grayscale > 0 || node.Filters.Brightness != 1f || node.Filters.Contrast != 1f)
                {
                    float b = node.Filters.Brightness;
                    float c = node.Filters.Contrast;
                    float t = (1.0f - c) / 2.0f;
                    float g = node.Filters.Grayscale;
                    float invG = 1f - g;

                    float lumR = 0.2126f * g;
                    float lumG = 0.7152f * g;
                    float lumB = 0.0722f * g;

                    float[] matrix = new float[] {
                        (lumR + invG) * c * b, (lumG) * c * b,        (lumB) * c * b,        0, t * 255,
                        (lumR) * c * b,        (lumG + invG) * c * b, (lumB) * c * b,        0, t * 255,
                        (lumR) * c * b,        (lumG) * c * b,        (lumB + invG) * c * b, 0, t * 255,
                        0,                     0,                     0,                     1, 0
                    };
                    colorFilter = SKColorFilter.CreateColorMatrix(matrix);
                }

                if (blurFilter != null && colorFilter != null)
                {
                    // El compose referencia ambos filtros; las referencias
                    // locales se liberan al salir del bloque (antes quedaban
                    // vivas hasta el finalizador en cada cambio de filtro).
                    using (blurFilter)
                    using (colorFilter)
                    using (var colorImageFilter = SKImageFilter.CreateColorFilter(colorFilter))
                        node._cachedFilterImageFilter = SKImageFilter.CreateCompose(blurFilter, colorImageFilter);
                }
                else if (blurFilter != null)
                    node._cachedFilterImageFilter = blurFilter;
                else if (colorFilter != null)
                    node._cachedFilterColorFilterOnly = colorFilter;

                node._lastFilterBlur = node.Filters.Blur;
                node._lastFilterGrayscale = node.Filters.Grayscale;
                node._lastFilterBrightness = node.Filters.Brightness;
                node._lastFilterContrast = node.Filters.Contrast;
            }

            _sharedPaint.ImageFilter = node._cachedFilterImageFilter;
            _sharedPaint.ColorFilter = node._cachedFilterColorFilterOnly;

            if (bg.Color1.A > 0 || bg.Color2.A > 0)
            {
                _sharedPaint.Style = SKPaintStyle.Fill;
                if (bg.IsGradient)
                {
                    float gradientAngle = float.IsFinite(bg.GradientAngle) ? bg.GradientAngle : 0f;
                    if (node._cachedGradientShader == null ||
                        node._lastGradientColor1 != bg.Color1 ||
                        node._lastGradientColor2 != bg.Color2 ||
                        node._lastGradientRect != rect ||
                        MathF.Abs(node._lastGradientAngle - gradientAngle) > 0.01f)
                    {
                        GetGradientPoints(rect, gradientAngle, out SKPoint gradStart, out SKPoint gradEnd);
                        node._cachedGradientShader?.Dispose();
                        node._cachedGradientShader = SKShader.CreateLinearGradient(
                            gradStart, gradEnd,
                            new SKColor[] { bg.Color1.ToSKColor(), bg.Color2.ToSKColor() }, null, SKShaderTileMode.Clamp);
                        node._lastGradientColor1 = bg.Color1;
                        node._lastGradientColor2 = bg.Color2;
                        node._lastGradientRect = rect;
                        node._lastGradientAngle = gradientAngle;
                    }
                    _sharedPaint.Shader = node._cachedGradientShader;
                    _sharedPaint.IsDither = true;
                }
                else
                {
                    _sharedPaint.Color = bg.Color1.ToSKColor();
                }

                DrawNodeRoundRect(canvas, rect, corners, _sharedPaint);

                _sharedPaint.Shader = null; // 👈 sin Dispose() — pertenece al cache del nodo (mismo patrón que ImageFilter)
                _sharedPaint.IsDither = false;
            }

            // 🔥 IMPORTANTE: NO se disponen aquí — pertenecen al cache del nodo, se liberan en ReleaseNativeResources()
            _sharedPaint.ImageFilter = null;
            _sharedPaint.ColorFilter = null;

            // 8. RIPPLE EFFECT EN NODO
            if (_isRippling && Enabled && node == _rippleNode && node.Ripple.Color.A > 0)
            {
                canvas.Save();
                if (HasAnyCorner(corners))
                {
                    // Clip cacheado: solo se reconstruye si cambia el rect o las esquinas.
                    if (node._cachedRippleClip == null ||
                        node._lastRippleClipRect != rect ||
                        !SameCorners(node._lastRippleClipCorners, corners))
                    {
                        using var rClipBuilder = new SKPathBuilder();
                        AddNodeRoundRect(rClipBuilder, rect, corners);
                        node._cachedRippleClip?.Dispose();
                        node._cachedRippleClip = rClipBuilder.Detach();
                        node._lastRippleClipRect = rect;
                        node._lastRippleClipCorners = corners;
                    }
                    canvas.ClipPath(node._cachedRippleClip, SKClipOperation.Intersect, true);
                }
                else canvas.ClipRect(rect, SKClipOperation.Intersect, true);

                // Paint cacheado: color * opacidad del ripple * fade.
                node._cachedRipplePaint ??= new SKPaint { IsAntialias = true };
                byte rippleAlpha = (byte)Math.Clamp(
                    node.Ripple.Color.A * node.Ripple.Opacity * _rippleOpacity, 0f, 255f);
                node._cachedRipplePaint.Color =
                    node.Ripple.Color.ToSKColor().WithAlpha(rippleAlpha);
                canvas.DrawCircle(_rippleCenter.X, _rippleCenter.Y, _rippleRadius, node._cachedRipplePaint);
                canvas.Restore();
            }

            // 9. BORDE — se pinta al final, después de imagen e hijos (ver 11.5)

            // 🔥 9.5  IMÁGENES DEL NODO — ZERO-ALLOC: decodifica una sola vez por referencia de Image
            if (node.Content.Image != null && node.Content.ImageOpacity > 0)
            {
                _sharedPaint.Reset();
                _sharedPaint.IsAntialias = true;

                if (node.Content.ImageOpacity < 1.0f)
                {
                    _sharedPaint.ColorFilter = SKColorFilter.CreateBlendMode(
                        SKColors.White.WithAlpha((byte)(node.Content.ImageOpacity * 255)), SKBlendMode.DstIn);
                }

                if (node._cachedContentImage == null || !ReferenceEquals(node._lastContentImageRef, node.Content.Image))
                {
                    node._cachedContentImage?.Dispose();
                    node._cachedContentImage = null;
                    using (var ms = new System.IO.MemoryStream())
                    {
                        node.Content.Image.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
                        ms.Position = 0;
                        node._cachedContentImage = SKImage.FromEncodedData(ms);
                    }
                    node._lastContentImageRef = node.Content.Image;
                }

                if (node._cachedContentImage != null)
                    canvas.DrawImage(node._cachedContentImage, rect,
                        GetContentImageSampling(node._cachedContentImage, rect), _sharedPaint);

                _sharedPaint.ColorFilter?.Dispose();
                _sharedPaint.ColorFilter = null;
            }

            // 9.6 DIBUJO PROPIO DEL NODO — tras fondo/imagen y antes de texto/hijos.
            // El delegado recibe DIPs y un canvas ya trasladado y recortado.
            if (!node.DrawOverChildren)
                DrawNodeCustom(canvas, node, rect);

            // 🔥 10.  TEXTO ALINEADO, WORDWRAP Y DECORACIONES MAS SVG  
            var textRect = rect;
            if (node.SvgPicture != null && node.IconPosition != IconAlign.Center)
            {
                switch (node.IconPosition)
                {
                    case IconAlign.Left: textRect.Left += node.SvgSize.Width + node.IconGap; break;
                    case IconAlign.Right: textRect.Right -= node.SvgSize.Width + node.IconGap; break;
                    case IconAlign.Top: textRect.Top += node.SvgSize.Height + node.IconGap; break;
                    case IconAlign.Bottom: textRect.Bottom -= node.SvgSize.Height + node.IconGap; break;
                }
            }
            if (!string.IsNullOrEmpty(node.Content.Text))
            {
                _sharedPaint.Reset();
                _sharedPaint.IsAntialias = true;
                _sharedFont ??= new SKFont();
                // Receta del badge: AA en grises (sin LCD sobre superficie con
                // alfa), tamaño físico entero y baseline anclada al píxel.
                // Subpixel + tamaño fraccionario repartían cada glifo entre
                // dos píxeles y era lo que hacía ver el texto "borroso".
                _sharedFont.Edging = SKFontEdging.Antialias;
                _sharedFont.Subpixel = false;
                _sharedFont.BaselineSnap = true;
                _sharedFont.Hinting = SKFontHinting.Full;
                _sharedFont.Embolden = false;
                _sharedPaint.Color = currentTextColor.ToSKColor();
                _sharedFont.Size = MathF.Max(1f, MathF.Round(S(node.Content.FontSize)));
                _sharedFont.Typeface = GetOrCreateTypeface(node.Content.FontFamily, node.Content.IsBold, node.Content.IsItalic);

                float tx = textRect.Left;
                SKTextAlign hAlign;
                if (node.Content.HorizontalAlignment == StringAlignment.Center) { hAlign = SKTextAlign.Center; tx = textRect.MidX; }
                else if (node.Content.HorizontalAlignment == StringAlignment.Far) { hAlign = SKTextAlign.Right; tx = textRect.Right; }
                else { hAlign = SKTextAlign.Left; }

                // Anclar el punto de apoyo al píxel físico. El tamaño ya es
                // entero; sin esto la baseline/centro fraccionarios vuelven a
                // suavizar el glifo aunque la fuente sea AA en grises.
                tx = MathF.Round(tx);

                if (node.Content.WordWrap)
                {
                    var lines = WrapTextSkia(node.Content.Text, _sharedFont, textRect.Width);
                    // Interlineado a píxel entero: evita que cada línea caiga
                    // en una fase distinta y unas se vean más nítidas que otras.
                    float lineHeight = MathF.Max(1f, MathF.Round(
                        _sharedFont.Metrics.Descent - _sharedFont.Metrics.Ascent));
                    float totalHeight = lines.Count * lineHeight;

                    float ty = MathF.Round(textRect.Top - _sharedFont.Metrics.Ascent);
                    if (node.Content.VerticalAlignment == StringAlignment.Center) ty = MathF.Round(textRect.MidY - (totalHeight / 2f) - _sharedFont.Metrics.Ascent);
                    else if (node.Content.VerticalAlignment == StringAlignment.Far) ty = MathF.Round(textRect.Bottom - totalHeight - _sharedFont.Metrics.Ascent);

                    float decorationOffset = MathF.Round(S(2f));
                    foreach (var line in lines)
                    {
                        canvas.DrawText(line, tx, ty, hAlign, _sharedFont, _sharedPaint);
                        if (node.Content.Decoration != TextDecoration.None)
                        {
                            SKRect lb = new SKRect();
                            _sharedFont.MeasureText(line, out lb);
                            float y = node.Content.Decoration == TextDecoration.Underline
                                ? MathF.Round(ty + decorationOffset)
                                : MathF.Round(ty - (lb.Height / 2f));
                            // MeasureText mide desde el origen, pero DrawText
                            // usa hAlign: centrar/derechar la línea igual que
                            // el texto (antes se desplazaba media anchura).
                            float textWidth = lb.Width;
                            float startX = hAlign switch
                            {
                                SKTextAlign.Center => tx - textWidth / 2f,
                                SKTextAlign.Right => tx - textWidth,
                                _ => tx
                            };
                            canvas.DrawLine(MathF.Round(startX), y,
                                MathF.Round(startX + textWidth), y, _sharedPaint);
                        }
                        ty += lineHeight;
                    }
                }
                else
                {
                    _sharedFont.MeasureText(node.Content.Text, out SKRect textBounds);

                    float ty;
                    if (node.Content.VerticalAlignment == StringAlignment.Center) ty = textRect.MidY - textBounds.MidY;
                    else if (node.Content.VerticalAlignment == StringAlignment.Far) ty = textRect.Bottom - textBounds.Bottom;
                    else ty = textRect.Top - textBounds.Top;
                    ty = MathF.Round(ty);

                    if (node.Content.Decoration != TextDecoration.None)
                    {
                        float y = node.Content.Decoration == TextDecoration.Underline
                            ? MathF.Round(ty + S(2f))
                            : MathF.Round(ty - (textBounds.Height / 2f));
                        float textWidth = textBounds.Width;
                        float startX = hAlign switch
                        {
                            SKTextAlign.Center => tx - textWidth / 2f,
                            SKTextAlign.Right => tx - textWidth,
                            _ => tx
                        };
                        canvas.DrawLine(MathF.Round(startX), y,
                            MathF.Round(startX + textWidth), y, _sharedPaint);
                    }

                    canvas.DrawText(node.Content.Text, tx, ty, hAlign, _sharedFont, _sharedPaint);
                }
            }            
            // 10.5. SVG ICON — vectorial, escala sin pixelar (🔥 FIX: Matriz corregida)
            if (node.SvgPicture != null)
            {
                _sharedPaint.Reset();
                _sharedPaint.IsAntialias = true;

                if (currentIconColor != Color.Empty)
                {
                    if (node._cachedSvgTint == null || node._lastSvgTintColor != currentIconColor)
                    {
                        node._cachedSvgTint?.Dispose();
                        node._cachedSvgTint = SKColorFilter.CreateBlendMode(
                            new SKColor(currentIconColor.R, currentIconColor.G, currentIconColor.B, currentIconColor.A),
                            SKBlendMode.SrcIn);
                        node._lastSvgTintColor = currentIconColor;
                    }
                    _sharedPaint.ColorFilter = node._cachedSvgTint;
                }

                var cull = node.SvgPicture.CullRect;
                float scaleX = cull.Width > 0 ? node.SvgSize.Width / cull.Width : 1f;
                float scaleY = cull.Height > 0 ? node.SvgSize.Height / cull.Height : 1f;

                float px, py;
                switch (node.IconPosition)
                {
                    case IconAlign.Left: px = rect.Left; py = rect.MidY - node.SvgSize.Height / 2f; break;
                    case IconAlign.Right: px = rect.Right - node.SvgSize.Width; py = rect.MidY - node.SvgSize.Height / 2f; break;
                    case IconAlign.Top: px = rect.MidX - node.SvgSize.Width / 2f; py = rect.Top; break;
                    case IconAlign.Bottom: px = rect.MidX - node.SvgSize.Width / 2f; py = rect.Bottom - node.SvgSize.Height; break;
                    default: px = rect.MidX - node.SvgSize.Width / 2f; py = rect.MidY - node.SvgSize.Height / 2f; break;
                }

                // 🔥 FIX PIXELADO: Compensar el offset del CullRect para que el SVG se dibuje nítido
                var matrix = SKMatrix.CreateScaleTranslation(scaleX, scaleY, px - cull.Left * scaleX, py - cull.Top * scaleY);

                canvas.Save();
                canvas.Concat(in matrix);
                canvas.DrawPicture(node.SvgPicture, _sharedPaint);
                canvas.Restore();

                _sharedPaint.Reset();
            }

            // 11. RECURSIVIDAD DE HIJOS
            if (node.Children.Count > 0)
            {
                canvas.Save();
                if (HasAnyCorner(corners))
                {
                    // Clip de hijos cacheado por nodo (antes se creaba por frame).
                    if (node._cachedChildrenClip == null ||
                        node._lastChildrenClipRect != rect ||
                        !SameCorners(node._lastChildrenClipCorners, corners))
                    {
                        using var clipPathBuilder = new SKPathBuilder();
                        AddNodeRoundRect(clipPathBuilder, rect, corners);
                        node._cachedChildrenClip?.Dispose();
                        node._cachedChildrenClip = clipPathBuilder.Detach();
                        node._lastChildrenClipRect = rect;
                        node._lastChildrenClipCorners = corners;
                    }
                    canvas.ClipPath(node._cachedChildrenClip, SKClipOperation.Intersect, true);
                }
                else canvas.ClipRect(rect, SKClipOperation.Intersect, true);

                foreach (var child in node.Children) RenderNodeTree(canvas, child);
                canvas.Restore();
            }

            // 11.4 DIBUJO PROPIO SOBRE LOS HIJOS — para bordes, agujas o badges
            // que deben quedar por encima del contenido del nodo.
            if (node.DrawOverChildren)
                DrawNodeCustom(canvas, node, rect);

            // 11.5 BORDE ASIMÉTRICO — al final para que el borde interior no
            // quede tapado por la imagen estirada o por hijos con padding 0.
            if (bd.NormalColor.A > 0)
            {
                _sharedPaint.Reset();
                _sharedPaint.IsAntialias = true;
                _sharedPaint.Style = SKPaintStyle.Stroke;
                _sharedPaint.Color = bd.NormalColor.ToSKColor();

                bool isUniform = bd.Thickness.Top == bd.Thickness.Right && bd.Thickness.Top == bd.Thickness.Bottom && bd.Thickness.Top == bd.Thickness.Left;

                if (isUniform && bd.Thickness.Top > 0)
                {
                    // Borde hacia dentro: el centro del trazo se desplaza media
                    // pluma. Un borde de 1 px queda en [0,1] y no se reparte
                    // entre dos píxeles (antes se veía gris y suave).
                    float thickness = MathF.Max(0.5f, bd.Thickness.Top);
                    if (rect.Width > thickness && rect.Height > thickness)
                    {
                        _sharedPaint.StrokeWidth = thickness;
                        float inset = thickness / 2f;
                        DrawNodeRoundRect(canvas, InsetRect(rect, inset),
                            InsetCorners(corners, inset), _sharedPaint);
                    }
                }
                else if (!isUniform)
                {
                    if (bd.Thickness.Top > 0) { _sharedPaint.StrokeWidth = bd.Thickness.Top; canvas.DrawLine(rect.Left, rect.Top + bd.Thickness.Top / 2, rect.Right, rect.Top + bd.Thickness.Top / 2, _sharedPaint); }
                    if (bd.Thickness.Right > 0) { _sharedPaint.StrokeWidth = bd.Thickness.Right; canvas.DrawLine(rect.Right - bd.Thickness.Right / 2, rect.Top, rect.Right - bd.Thickness.Right / 2, rect.Bottom, _sharedPaint); }
                    if (bd.Thickness.Bottom > 0) { _sharedPaint.StrokeWidth = bd.Thickness.Bottom; canvas.DrawLine(rect.Left, rect.Bottom - bd.Thickness.Bottom / 2, rect.Right, rect.Bottom - bd.Thickness.Bottom / 2, _sharedPaint); }
                    if (bd.Thickness.Left > 0) { _sharedPaint.StrokeWidth = bd.Thickness.Left; canvas.DrawLine(rect.Left + bd.Thickness.Left / 2, rect.Top, rect.Left + bd.Thickness.Left / 2, rect.Bottom, _sharedPaint); }
                }
            }

            // 12. BADGE — zero-alloc, top-right del nodo
            if (node.Badge.IsVisible)
            {
                float bHalf = (float)(node.Badge.Size * 0.5);
                // Alinear al píxel el centro evita el borde y el dígito
                // borrosos cuando el layout cae en coordenadas fraccionarias.
                float bX = MathF.Round(node.Layout.Right + (float)node.Badge.OffsetX - bHalf);
                float bY = MathF.Round(node.Layout.Top + (float)node.Badge.OffsetY + bHalf);

                _sharedPaint.Reset();
                _sharedPaint.IsAntialias = true;
                _sharedPaint.Style = SKPaintStyle.Fill;
                _sharedPaint.Color = node.Badge.Background.ToSKColor();
                canvas.DrawCircle(bX, bY, bHalf, _sharedPaint);

                if (!string.IsNullOrEmpty(node.Badge.Text))
                {
                    _sharedPaint.Color = node.Badge.TextColor.ToSKColor();
                    // Fuente propia del badge: reutilizar `_sharedFont` dejaba
                    // Embolden=true y el subpixel del texto de contenido, lo
                    // que emborronaba el dígito (y contaminaba nodos vecinos).
                    if (_sharedBadgeFont == null)
                    {
                        _sharedBadgeFont = new SKFont
                        {
                            Typeface = GetOrCreateTypeface("Segoe UI", true, false),
                            Embolden = false,               // typeface Bold real, sin faux-bold
                            Subpixel = false,               // sin LCD sobre superficie con alfa
                            Edging = SKFontEdging.Antialias,
                            Hinting = SKFontHinting.Full
                        };
                    }
                    _sharedBadgeFont.Size = Math.Max(8f, MathF.Round((float)(node.Badge.Size * 0.55)));

                    SKFontMetrics metrics = _sharedBadgeFont.Metrics;
                    float baseline = MathF.Round(bY - (metrics.Ascent + metrics.Descent) / 2f);
                    canvas.DrawText(node.Badge.Text, bX, baseline, SKTextAlign.Center, _sharedBadgeFont, _sharedPaint);
                }

                _sharedPaint.Reset();
            }

            if (currentOpacity < 1.0f) canvas.Restore();
            canvas.Restore();
        }

        /// <summary>
        /// Temas
        /// </summary>
        private Action? _themeUpdater;

        public void WatchTheme(Action updater)
        {
            // limpia suscripción previa
            if (_themeUpdater != null)
                AppTheme.ThemeChanged -= _themeUpdater;

            _themeUpdater = updater;
            AppTheme.ThemeChanged += _themeUpdater;
        }

       

        protected void DrawBaseEngine(SKCanvas canvas, SKRect shadowRect, float activeBorder)
        {
            if (canvas == null) return;

            _sharedPaint ??= new SKPaint { IsAntialias = true };
            _sharedPath ??= new SKPath();

            _sharedPaint.Reset();
            _sharedPaint.ImageFilter = null;
            _sharedPaint.Shader?.Dispose();
            _sharedPaint.Shader = null;

            float rad = Math.Max(0, S(BorderRadius));
            if (_lastBasePathRect != shadowRect || _lastBasePathRadius != rad)
            {
                using var sharedPathBuilder = new SKPathBuilder();
                sharedPathBuilder.AddRoundRect(shadowRect, rad, rad);
                _sharedPath.Dispose();
                _sharedPath = sharedPathBuilder.Detach();
                _lastBasePathRect = shadowRect;
                _lastBasePathRadius = rad;
            }

            var fillRect = new SKRect(shadowRect.Left + activeBorder / 2f, shadowRect.Top + activeBorder / 2f,
                                      shadowRect.Right - activeBorder / 2f, shadowRect.Bottom - activeBorder / 2f);

            // Relleno interior: path cacheado (antes se creaba por frame).
            float innerRad = Math.Max(0, rad - (activeBorder / 2f));
            if (_cachedFillPath == null ||
                _lastFillRect != fillRect ||
                !(Math.Abs(_lastFillInnerRadius - innerRad) <= 0.01f))
            {
                using var fillPathBuilder = new SKPathBuilder();
                fillPathBuilder.AddRoundRect(fillRect, innerRad, innerRad);
                _cachedFillPath?.Dispose();
                _cachedFillPath = fillPathBuilder.Detach();
                _lastFillRect = fillRect;
                _lastFillInnerRadius = innerRad;
            }
            SKPath fillPath = _cachedFillPath!;
            CalculateStateColors(out Color bgColor1, out Color bgColor2, out Color borderColorTarget);

            var acrylicFilter = GetOrCreateAcrylicFilter();
            _sharedPaint.ImageFilter = acrylicFilter;
            _sharedPaint.Style = SKPaintStyle.Fill;

            if (UseGradient)
            {
                if (_cachedBaseGradientShader == null ||
                    _lastBaseGradientColor1 != bgColor1 ||
                    _lastBaseGradientColor2 != bgColor2 ||
                    _lastBaseGradientRect != fillRect)
                {
                    _cachedBaseGradientShader?.Dispose();
                    _cachedBaseGradientShader = SKShader.CreateLinearGradient(
                        new SKPoint(fillRect.Left, fillRect.Top),
                        new SKPoint(fillRect.Right, fillRect.Bottom),
                        new SKColor[] { bgColor1.ToSKColor(), bgColor2.ToSKColor() },
                        null, SKShaderTileMode.Clamp);
                    _lastBaseGradientColor1 = bgColor1;
                    _lastBaseGradientColor2 = bgColor2;
                    _lastBaseGradientRect = fillRect;
                }
                _sharedPaint.Shader = _cachedBaseGradientShader;
                _sharedPaint.IsDither = true; // banding visible en fondos grandes/oscuros
                canvas.DrawPath(fillPath, _sharedPaint);
                _sharedPaint.Shader = null; // 👈 sin Dispose() — pertenece al cache del control
                _sharedPaint.IsDither = false;
            }
            else
            {
                _sharedPaint.Color = bgColor1.ToSKColor();
                canvas.DrawPath(fillPath, _sharedPaint);
            }

            if (activeBorder > 0)
            {
                _sharedPaint.Style = SKPaintStyle.Stroke;
                _sharedPaint.StrokeWidth = activeBorder;
                _sharedPaint.ImageFilter = null;
                _sharedPaint.Color = borderColorTarget.ToSKColor();
                canvas.DrawPath(_sharedPath, _sharedPaint);
            }

            var shadowFilter = GetOrCreateShadowFilter();
            if (shadowFilter != null)
            {
                _sharedPaint.ImageFilter = shadowFilter;
                _sharedPaint.Style = SKPaintStyle.Fill;
                _sharedPaint.Color = SKColors.Transparent;
                canvas.DrawPath(_sharedPath, _sharedPaint);
                _sharedPaint.ImageFilter = null;
            }

            _sharedPaint.Reset();
        }

        private void UpdateCachedClipPath()
        {
            try
            {
                SafeDispose(ref _cachedClipPath);

                // 🔥 INTELIGENCIA ESPACIAL EN EL RECORTE
                float maxBorder = Math.Max(BorderThickness, FocusThickness);
                float maxShadowSpace = UseShadow ? S(ShadowBlur) : 0;

                float margin = maxShadowSpace + S(maxBorder / 2f);
                float activeBorder = S(IsFocusedControl ? FocusThickness : BorderThickness);

                var shadowRectSK = new SKRect(margin, margin, Width - margin, Height - margin);
                var contentRectSK = shadowRectSK;
                contentRectSK.Inflate(-(activeBorder / 2f), -(activeBorder / 2f));

                // Curva matemática perfecta restando la mitad del borde
                float innerRadius = Math.Max(0, S(BorderRadius) - (activeBorder / 2f));
                using var clipPathBuilder2 = new SKPathBuilder();
                clipPathBuilder2.AddRoundRect(contentRectSK, innerRadius, innerRadius);
                _cachedClipPath = clipPathBuilder2.Detach();
            }
            catch { /* no crash on update */ }
        }

        protected virtual void DrawSkiaImage(SKCanvas canvas, SKRect contentRect) { /* tu implementación existente */ }
        protected virtual void DrawRipple(SKCanvas canvas) { /* tu implementación existente */ }
        protected virtual void PaintSkia(SKCanvas canvas, SKRect contentRect, SKRect paddedRect) { /* tu implementación existente */ }

        // =========================================================
        // 🔥 PASO FINAL: MODO FANTASMA (HIT-TESTING A NIVEL OS CON SCALE)
        // =========================================================
        private static Point GetLParamPoint(IntPtr lParam)
        {
            int val = unchecked((int)(long)lParam);
            return new Point((short)(val & 0xffff), (short)((val >> 16) & 0xffff));
        }
        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x0014) return; // WM_ERASEBKGND (Cero parpadeos nativos)

            const int WM_NCHITTEST = 0x0084;
            const int HTTRANSPARENT = -1;

            if (m.Msg == WM_NCHITTEST && !DesignMode && Enabled)
            {
                base.WndProc(ref m); // Dejamos que Windows haga su cálculo base
                if (m.Result.ToInt32() == 1 && !_logicalBounds.IsEmpty && EngineOffset != PointF.Empty)
                {
                    Point screenPoint = GetLParamPoint(m.LParam);
                    Point clientPoint = this.PointToClient(screenPoint);

                    // 🎯 Misma fuente de verdad que UpdatePhysicalBounds: reutilizamos maxLeft/Right/Top/Bottom
                    // en vez de descartarlos, para que hit-test y expansión de HWND coincidan siempre.
                    // En VisualNode la escala del control no se dibuja: solo la
                    // del nodo (CalculateBaseOverflow). El camino legacy usa la
                    // propiedad del control.
                    float currentScaleX = _visualNode != null ? 1f : Math.Max(1f, this.ScaleX);
                    float currentScaleY = _visualNode != null ? 1f : Math.Max(1f, this.ScaleY);
                    float maxLeft = 0f, maxRight = 0f, maxTop = 0f, maxBottom = 0f;
                    float badgeLeft = 0f, badgeRight = 0f, badgeTop = 0f, badgeBottom = 0f;

                    // Base del árbol (translate/escala CSS): debe coincidir con
                    // UpdatePhysicalBounds para que el clic llegue al dibujado.
                    if (_visualNode != null)
                    {
                        CalculateBaseOverflow(_visualNode, ref currentScaleX, ref currentScaleY,
                            ref maxLeft, ref maxRight, ref maxTop, ref maxBottom);
                        CalculateBadgeOverflow(_visualNode,
                            ref badgeLeft, ref badgeRight, ref badgeTop, ref badgeBottom);
                    }

                    if (_visualNode != null && (_isAnimating || _isHoveringInternal || _isMouseDownInternal))
                    {
                        CalculateMaxOverflow(_visualNode, ref currentScaleX, ref currentScaleY,
                            ref maxLeft, ref maxRight, ref maxTop, ref maxBottom);
                    }

                    float logicalW = _logicalBounds.IsEmpty ? this.Width : _logicalBounds.Width;
                    float logicalH = _logicalBounds.IsEmpty ? this.Height : _logicalBounds.Height;
                    float scaleExW = logicalW * (currentScaleX - 1f) / 2f;
                    float scaleExH = logicalH * (currentScaleY - 1f) / 2f;

                    // 🚀 FIX: LTRB idéntico al de UpdatePhysicalBounds (exLeft/exRight/exTop/exBottom)
                    RectangleF drawnArea = RectangleF.FromLTRB(
                        EngineOffset.X + this.TranslateX - (scaleExW + maxLeft + badgeLeft),
                        EngineOffset.Y + this.TranslateY - (scaleExH + maxTop + badgeTop),
                        EngineOffset.X + this.TranslateX + logicalW + (scaleExW + maxRight + badgeRight),
                        EngineOffset.Y + this.TranslateY + logicalH + (scaleExH + maxBottom + badgeBottom)
                    );

                    // Damos 1px de margen de seguridad (Inflate) para absorber errores de redondeo nativo de Windows
                    drawnArea.Inflate(1f, 1f);

                    // Evaluamos las coordenadas exactas pasando X y Y como floats
                    if (!drawnArea.Contains(clientPoint.X, clientPoint.Y))
                    {
                        m.Result = (IntPtr)HTTRANSPARENT;
                    }
                }
                return;
            }

            base.WndProc(ref m);
        }
    }
}
