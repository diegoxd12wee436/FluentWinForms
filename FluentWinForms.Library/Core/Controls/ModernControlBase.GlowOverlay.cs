#nullable enable
using System;
using System.Drawing;
using System.Threading;
using System.Windows.Forms;
using SkiaSharp;

namespace FluentWinForms.Core
{
    public abstract partial class ModernControlBase
    {
        /// <summary>El overlay Skia está activo para este control/padre.</summary>
        internal bool UsesSkiaGlowOverlay =>
            ModernGlowOverlay.IsAttached(Parent);

        /// <summary>
        /// Hay una sombra/glow visible configurado en el nodo raíz. El overlay
        /// solo se adjunta cuando hace falta, no por tener controles modernos.
        /// </summary>
        internal bool HasGlow =>
            _visualNode is { } node &&
            node.Shadow.Radius > 0f &&
            node.Shadow.Color.A > 0;

        private Control? _overlayAttachParent;
        private EventHandler? _overlayAttachHandler;
        private int _overlayNotifyQueued;

        protected override void OnParentChanged(EventArgs e)
        {
            base.OnParentChanged(e);
            // Si el padre anterior aún no tenía handle, no dejar el hook.
            UnhookOverlayAttach();
            if (!DesignMode && ModernGlowOverlay.Enabled && Parent != null && HasGlow)
            {
                Control parent = Parent;
                if (parent.IsHandleCreated)
                {
                    // Fallback por si el handle se recrea antes del callback.
                    HookOverlayAttach(parent);
                    // El padre ya existe: adjuntar después del evento actual.
                    try { parent.BeginInvoke(new Action(() => AttachDeferred(parent))); }
                    catch { AttachDeferred(parent); }
                }
                else
                {
                    HookOverlayAttach(parent);
                }
            }
            // Al cambiar de padre hay que recalcular el margen: si el nuevo
            // padre no tiene overlay, el control debe volver a dibujar la
            // sombra completa en su HWND (y viceversa).
            try
            {
                if (Parent != null && !Parent.IsDisposed &&
                    Parent.ClientSize.Width > 0 && Parent.ClientSize.Height > 0)
                    RefreshPhysicalBounds();
            }
            catch { }
            NotifyGlowOverlay();
        }

        private void HookOverlayAttach(Control parent)
        {
            UnhookOverlayAttach();
            _overlayAttachParent = parent;
            EventHandler? handler = null;
            handler = (s, args) =>
            {
                if (ReferenceEquals(_overlayAttachHandler, handler))
                {
                    parent.HandleCreated -= handler;
                    _overlayAttachParent = null;
                    _overlayAttachHandler = null;
                }
                AttachDeferred(parent);
            };
            _overlayAttachHandler = handler;
            parent.HandleCreated += handler;
        }

        private void UnhookOverlayAttach()
        {
            if (_overlayAttachParent != null && _overlayAttachHandler != null)
            {
                try { _overlayAttachParent.HandleCreated -= _overlayAttachHandler; }
                catch { }
            }
            _overlayAttachParent = null;
            _overlayAttachHandler = null;
        }

        private void AttachDeferred(Control parent)
        {
            if (!ModernGlowOverlay.Enabled || DesignMode || !HasGlow || parent.IsDisposed || IsDisposed)
            {
                UnhookOverlayAttach();
                return;
            }
            if (!ReferenceEquals(Parent, parent)) return;
            if (!parent.IsHandleCreated)
            {
                // El handle se destruyó entre el BeginInvoke y el callback.
                HookOverlayAttach(parent);
                return;
            }
            ModernGlowOverlay.Attach(parent);
            if (ModernGlowOverlay.IsAttached(parent)) UnhookOverlayAttach();
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            NotifyGlowOverlay();
        }

        internal void NotifyGlowOverlay()
        {
            Control? parent = Parent;
            if (parent == null) return;

            // El tick de animación corre en el hilo de render. Request lee el
            // diccionario de overlays y Attach muta Controls: ambos deben
            // ejecutarse en el hilo UI. Los posts se coalescen para no crear
            // un BeginInvoke por frame.
            if (InvokeRequired)
            {
                if (Interlocked.Exchange(ref _overlayNotifyQueued, 1) == 1) return;
                try
                {
                    parent.BeginInvoke(new Action(() =>
                    {
                        Interlocked.Exchange(ref _overlayNotifyQueued, 0);
                        if (!IsDisposed) NotifyGlowOverlay();
                    }));
                }
                catch
                {
                    Interlocked.Exchange(ref _overlayNotifyQueued, 0);
                }
                return;
            }

            ModernGlowOverlay.Request(parent);
            // Un glow configurado después de estar parentado también debe
            // crear el overlay sin intervención del usuario.
            if (HasGlow && !DesignMode && ModernGlowOverlay.Enabled &&
                parent.IsHandleCreated && !parent.IsDisposed &&
                !ModernGlowOverlay.IsAttached(parent))
                ModernGlowOverlay.Attach(parent);
        }

        /// <summary>
        /// Entrega el bake del nodo raíz y su transformación en coordenadas del
        /// padre para que el overlay lo dibuje con Skia. No dibuja nada.
        /// </summary>
        internal bool TryGetRootGlow(out SKImage? image, out float x, out float y,
            out float scaleX, out float scaleY, out float centerX, out float centerY,
            out float rotation, out SKColorFilter? tintFilter)
        {
            image = null;
            x = y = centerX = centerY = 0f;
            scaleX = scaleY = 1f;
            rotation = 0f;
            tintFilter = null;

            RenderNode? node = _visualNode;
            if (node == null || node._cachedShadowImage == null) return false;
            if (node.Shadow.Radius <= 0f) return false;
            Color tint = ResolveShadowColor(node);
            if (tint.A <= 0) return false;
            tintFilter = EnsureShadowTintFilter(node, tint);

            float tx = node.TranslateX;
            float ty = node.TranslateY;
            scaleX = node.ScaleX;
            scaleY = node.ScaleY;
            rotation = node.Rotation;

            if (node.HoverProgress > 0)
            {
                float e = Easing.Calculate(node.Easing, node.HoverProgress);
                if (node.HoverState.TranslateX.HasValue) tx += (node.HoverState.TranslateX.Value - tx) * e;
                if (node.HoverState.TranslateY.HasValue) ty += (node.HoverState.TranslateY.Value - ty) * e;
                if (node.HoverState.Scale.HasValue)
                {
                    scaleX += (node.HoverState.Scale.Value - scaleX) * e;
                    scaleY += (node.HoverState.Scale.Value - scaleY) * e;
                }
            }

            if (node.PressProgress > 0)
            {
                float e = Easing.Calculate(node.Easing, node.PressProgress);
                if (node.PressState.TranslateX.HasValue) tx += (node.PressState.TranslateX.Value - tx) * e;
                if (node.PressState.TranslateY.HasValue) ty += (node.PressState.TranslateY.Value - ty) * e;
                if (node.PressState.Scale.HasValue)
                {
                    scaleX += (node.PressState.Scale.Value - scaleX) * e;
                    scaleY += (node.PressState.Scale.Value - scaleY) * e;
                }
            }

            if (!node.Enabled && node.DisabledState.Scale.HasValue)
            {
                scaleX = node.DisabledState.Scale.Value;
                scaleY = node.DisabledState.Scale.Value;
            }

            float baseX = _logicalBounds.X + TranslateX + tx;
            float baseY = _logicalBounds.Y + TranslateY + ty;

            x = baseX + node.Layout.Left - node._lastShadowImagePadLeft;
            y = baseY + node.Layout.Top - node._lastShadowImagePadTop;
            centerX = baseX + node.Layout.Left + node.Layout.Width * node.TransformOrigin.X;
            centerY = baseY + node.Layout.Top + node.Layout.Height * node.TransformOrigin.Y;
            image = node._cachedShadowImage;
            return true;
        }

        /// <summary>
        /// Color efectivo de la sombra con la misma interpolación que el
        /// render (base → hover → press → disabled). Antes se cambiaba en
        /// seco al 50 % del hover, que era el salto visible del halo.
        /// </summary>
        internal static Color ResolveShadowColor(RenderNode node)
        {
            Color color = node.Shadow.Color;

            if (node.HoverProgress > 0 && node.HoverState.Shadow.HasValue)
                color = LerpColor(color, node.HoverState.Shadow.Value.Color,
                    Easing.Calculate(node.Easing, node.HoverProgress));

            if (node.PressProgress > 0 && node.PressState.Shadow.HasValue)
                color = LerpColor(color, node.PressState.Shadow.Value.Color,
                    Easing.Calculate(node.Easing, node.PressProgress));

            if (!node.Enabled && node.DisabledState.Shadow.HasValue)
                color = node.DisabledState.Shadow.Value.Color;

            return color;
        }
    }
}
