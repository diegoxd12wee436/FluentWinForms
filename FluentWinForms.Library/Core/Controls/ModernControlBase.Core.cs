#nullable enable
#pragma warning disable CA1416 // Silencia la advertencia de compatibilidad de System.Drawing
#pragma warning disable IDE0090 // Silencia sugerencias de simplificar 'new'
#pragma warning disable IDE0028 // Silencia sugerencias de inicialización de colecciones

using FluentWinForms.Custom_Controls;
using SkiaSharp;
using System;
using System.Collections.Concurrent; // 🔥 INYECCIÓN: Para Caché Concurrente
using System.Collections.Generic;
using System.Collections.Specialized; // 🔥 INYECCIÓN: Para Reactividad del Árbol
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices; // 🔥 INYECCIÓN: Para CopyMemory
using System.Threading;
using System.Windows.Forms;

namespace FluentWinForms.Core
{
    public enum RenderLayer { Background, Shadow, Acrylic, Image, Ripple, Content, Overlay }

    // 🔥 INYECCIÓN PRO: Ocultamos el motor base del Toolbox para que VS no crashee
    [ToolboxItem(false)]
    public abstract partial class ModernControlBase : Control
    {
        // 🔥 INYECCIÓN PRO: Retorno al DllImport infalible (evita el error de Partial Method en el diseñador)
        [DllImport("kernel32.dll", EntryPoint = "RtlMoveMemory", SetLastError = false)]
        private static extern void RtlMoveMemory(IntPtr dest, IntPtr src, uint count);
       
        // 🔥 INYECCIÓN CACHÉ PRO: Mata la fuga de memoria y soporta Cursiva (Italic)
        private static readonly ConcurrentDictionary<(string family, bool bold, bool italic), SKTypeface> _typefaceCache = new();

        protected internal static SKTypeface GetOrCreateTypeface(string family, bool bold, bool italic)
        {
            var key = (family, bold, italic);
            return _typefaceCache.GetOrAdd(key, k =>
            {
                return SKTypeface.FromFamilyName(k.family,
                    k.bold ? SKFontStyleWeight.Bold : SKFontStyleWeight.Normal,
                    SKFontStyleWidth.Normal,
                    k.italic ? SKFontStyleSlant.Italic : SKFontStyleSlant.Upright); // 🔥 LA CURSIVA NACE AQUÍ
            });
        }       

        // 🔥 INYECCIÓN: El nodo raíz de la UI (El Lienzo)
        private RenderNode? _visualNode;
        private readonly HashSet<RenderNode> _subscribedNodes = new();

        [Browsable(false)]
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public RenderNode? VisualNode
        {
            get => _visualNode;
            set
            {
                UnsubscribeAllNodes();
                RenderNode? oldNode = _visualNode;

                _visualNode = value;
                _rippleNode = null;

                SubscribeTree(_visualNode);
                if (_visualNode != null && Width > 0 && Height > 0)
                    FluentWinForms.Core.LayoutEngine.ComputeLayout(_visualNode, new RectangleF(0, 0, Width, Height));

                // El árbol viejo se descarta: liberar todo (incluido SVG) salvo
                // el nuevo root si era descendiente suyo. Si el nuevo root
                // CONTIENE al viejo, el viejo sigue en el árbol nuevo: no liberar.
                bool oldInNew = oldNode != null && value != null && IsNodeInTree(oldNode, value);
                if (oldNode != null && !ReferenceEquals(oldNode, value) && !oldInNew)
                    oldNode.ReleaseNativeResources(value);

                ClearDetachedNodeState();
                RefreshVisuals();
            }
        }

        private void SubscribeTree(RenderNode? node)
        {
            if (node == null) return;
            if (_subscribedNodes.Add(node))
                node.Children.CollectionChanged += VisualNode_ChildrenChanged;
            for (int i = 0; i < node.Children.Count; i++)
                SubscribeTree(node.Children[i]);
        }

        private void UnsubscribeAllNodes()
        {
            foreach (var node in _subscribedNodes)
                node.Children.CollectionChanged -= VisualNode_ChildrenChanged;
            _subscribedNodes.Clear();
        }

        private static void CollectNodes(RenderNode? node, HashSet<RenderNode> set)
        {
            if (node == null) return;
            set.Add(node);
            for (int i = 0; i < node.Children.Count; i++)
                CollectNodes(node.Children[i], set);
        }

        /// <summary>
        /// Reconcilia las suscripciones recursivas tras cualquier cambio de
        /// Children (incluye nietos, Clear/Reset y Replace).
        /// </summary>
        private void SyncNodeSubscriptions()
        {
            var current = new HashSet<RenderNode>();
            CollectNodes(_visualNode, current);

            var stale = new List<RenderNode>();
            foreach (var node in _subscribedNodes)
                if (!current.Contains(node)) stale.Add(node);
            foreach (var node in stale)
            {
                node.Children.CollectionChanged -= VisualNode_ChildrenChanged;
                _subscribedNodes.Remove(node);
            }
            foreach (var node in current)
            {
                if (_subscribedNodes.Add(node))
                    node.Children.CollectionChanged += VisualNode_ChildrenChanged;
            }
        }

        // 🔥 FIX REACTIVIDAD: Cuando el programador hace AddChild, esto acomoda todo
        private void VisualNode_ChildrenChanged(object? sender, NotifyCollectionChangedEventArgs e)
        {
            SyncNodeSubscriptions();
            if (_visualNode != null)
            {
                // Si el control aún no tiene tamaño (builder antes de Apply),
                // no recalcular: borraría el Layout declarado con .Layout(x,y).
                if (Width > 0 && Height > 0)
                    FluentWinForms.Core.LayoutEngine.ComputeLayout(_visualNode, new RectangleF(0, 0, Width, Height));
                ClearDetachedNodeState();
                RefreshVisuals();
            }
        }

        /// <summary>Pone a null los punteros a nodos que ya no están en el árbol.</summary>
        private void ClearDetachedNodeState()
        {
            if (_visualNode == null)
            {
                if (_currentHoveredNode != null) _currentHoveredNode.IsHovered = false;
                if (_currentPressedNode != null) _currentPressedNode.IsPressed = false;
                _currentHoveredNode = null;
                _currentPressedNode = null;
                _rippleNode = null;
                _isRippling = false;
                _rippleOpacity = 0f;
                return;
            }

            if (_currentHoveredNode != null && !IsNodeInTree(_currentHoveredNode, _visualNode))
            {
                _currentHoveredNode.IsHovered = false;
                _currentHoveredNode = null;
            }
            if (_currentPressedNode != null && !IsNodeInTree(_currentPressedNode, _visualNode))
            {
                _currentPressedNode.IsPressed = false;
                _currentPressedNode = null;
            }
            if (_rippleNode != null && !IsNodeInTree(_rippleNode, _visualNode))
            {
                _rippleNode = null;
                _isRippling = false;
                _rippleOpacity = 0f;
            }
        }

        private static bool IsNodeInTree(RenderNode node, RenderNode root)
        {
            if (ReferenceEquals(node, root)) return true;
            for (int i = 0; i < root.Children.Count; i++)
                if (IsNodeInTree(node, root.Children[i])) return true;
            return false;
        }
        //Desing
        public ControlBuilder<ModernControlBase> Design()
        {
            VisualNode ??= new RenderNode();

            var builder = new ControlBuilder<ModernControlBase>(VisualNode!, this);

            builder.OnApplied = node =>
            {
                // Pasar por el setter: suscripciones recursivas, oldInNew y
                // limpieza de punteros; el setter ya recalcula layout/refresh.
                VisualNode = node;
            };
            return builder;
        }



        #region 🔵 Escalado DPI (Nivel Producción)
        protected float _dpiScale = 1.0f;
        protected float S(float value) => value * _dpiScale;

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);

            // Un BeginInvoke pendiente pudo descartarse al recrear/destruir el
            // handle: sin este reset el flag quedaría en 1 y se ignorarían
            // todos los cambios de tema futuros.
            Interlocked.Exchange(ref _themeUpdateQueued, 0);

            // DeviceDpi ya es válido tras crear el handle: evita un HDC GDI
            // (CreateGraphics) solo para leer el DPI.
            int dpi = DeviceDpi;
            if (dpi > 0) _dpiScale = dpi / 96f;
            RebuildCanvas();
            UpdatePhysicalBounds(); // 🔥 Reserva margen de sombra/glow ANTES del primer paint

            if (!AnimationManager.IsRunning) AnimationManager.Start();

            // 🔥 FIX TEMAS: Suscripción a cambios globales de AppTheme
            // 🔥 FIX TEMAS: Evita la doble suscripción si WinForms recrea el Handle
            AppTheme.ThemeChanged -= OnThemeChanged;
            AppTheme.ThemeChanged += OnThemeChanged;
        }

        private int _themeUpdateQueued;

        private void OnThemeChanged()
        {
            if (IsDisposed) return;

            // ApplyTheme y SystemEvents.UserPreferenceChanged pueden llegar
            // desde un hilo ajeno. ClearCaches libera filtros Skia e Update()
            // lanza WM_PAINT: ambos chocarían con el hilo UI que está pintando.
            if (InvokeRequired)
            {
                if (Interlocked.Exchange(ref _themeUpdateQueued, 1) == 1) return;
                try
                {
                    BeginInvoke(new Action(() =>
                    {
                        Interlocked.Exchange(ref _themeUpdateQueued, 0);
                        if (!IsDisposed) OnThemeChanged();
                    }));
                }
                catch
                {
                    Interlocked.Exchange(ref _themeUpdateQueued, 0);
                }
                return;
            }

            ClearCaches();
            // Repintar en el acto antes de avisar al overlay: si el tema
            // reconstruye el árbol, la sombra se rehornea aquí y el overlay
            // recibe una imagen válida (antes pintaba un frame vacío).
            if (IsHandleCreated && Visible)
            {
                try { Update(); } catch { }
            }
            RefreshVisuals();
        }

        protected override void OnDpiChangedAfterParent(EventArgs e)
        {
            float oldScale = _dpiScale;
            _dpiScale = DeviceDpi / 96f;   // FASE 1b

            // El HWND lo escala WinForms, pero el árbol visual (Layout de los
            // nodos) conserva el tamaño de diseño. Escalarlo por el factor
            // real evita el recorte a DPI menor y el texto "chico" a DPI mayor.
            float factor = oldScale > 0f ? _dpiScale / oldScale : 1f;
            if (_visualNode != null && Math.Abs(factor - 1f) > 0.001f)
                ScaleNodeLayout(_visualNode, factor);

            ClearCaches();
            UpdatePhysicalBounds();        // FASE 1: recalcula el margen desde el tamaño LÓGICO
            RebuildCanvas();
            base.OnDpiChangedAfterParent(e);
        }

        private static void ScaleNodeLayout(RenderNode node, float factor)
        {
            var l = node.Layout;
            node.Layout = new RectangleF(l.X * factor, l.Y * factor, l.Width * factor, l.Height * factor);

            if (node.Badge.IsVisible)
            {
                var b = node.Badge;
                b.Size = (float)(b.Size * factor);
                b.OffsetX = (float)(b.OffsetX * factor);
                b.OffsetY = (float)(b.OffsetY * factor);
                node.Badge = b;
            }

            node.Spacing *= factor;
            node.GridMinColumnWidth *= factor;

            for (int i = 0; i < node.Children.Count; i++)
                ScaleNodeLayout(node.Children[i], factor);
        }

        // FASE 1: WinForms debe escalar el rectángulo LÓGICO (el del botón), no el inflado con margen.
        protected override Rectangle GetScaledBounds(Rectangle bounds, SizeF factor, BoundsSpecified specified)
        {
            Rectangle source = _logicalBounds.IsEmpty ? bounds : _logicalBounds;
            Rectangle scaled = base.GetScaledBounds(source, factor, specified);
            return scaled;
        }
        protected override void ScaleControl(SizeF factor, BoundsSpecified specified)
        {
            base.ScaleControl(factor, specified);
        }
        #endregion

        protected virtual RenderLayer[] GetRenderOrder() =>
            new[] { RenderLayer.Background, RenderLayer.Shadow, RenderLayer.Acrylic, RenderLayer.Image, RenderLayer.Ripple, RenderLayer.Content, RenderLayer.Overlay };

        #region 🔵 Propiedades Visuales Base (Híbridas)
        private Color _backgroundColor = Color.White;
        [Category("Modern - Appearance")]
        [Description("El color de fondo del control. Si 'UseGradient' está habilitado, se usará como el primer color del degradado.\nThe background color of the control. If 'UseGradient' is enabled, it will be used as the first color of the gradient.")]
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Visible)]
        public Color BackgroundColor { get => _backgroundColor; set { _backgroundColor = value; RefreshVisuals(); } }

        private Color _backgroundColor2 = Color.LightGray;
        [Category("Modern - Appearance")]
        [Description("El segundo color de fondo del control cuando 'UseGradient' está habilitado.\nThe second background color of the control when 'UseGradient' is enabled.")]
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Visible)]
        public Color BackgroundColor2 { get => _backgroundColor2; set { _backgroundColor2 = value; RefreshVisuals(); } }

        private bool _useGradient = false;
        [Category("Modern - Appearance")]
        [Description("Habilita o deshabilita el uso de degradado de fondo.\nEnable or disable the use of background gradient.")]
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Visible)]
        public bool UseGradient { get => _useGradient; set { _useGradient = value; ClearCaches(); RefreshVisuals(); } }

        private Color _borderColor = Color.Transparent;
        [Category("Modern - Appearance")]
        [Description("El color del borde del control. Si 'BorderThickness' esta activo .\nThe border color of the control. If 'BorderThickness' is active.")]
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Visible)]
        public Color BorderColor { get => _borderColor; set { _borderColor = value; RefreshVisuals(); } }

        private float _borderThickness = 0;
        [Category("Modern - Appearance")]
        [Description("El grosor del borde del control. Si es 0, no se dibujará ningún borde.\nThe thickness of the control's border. If 0, no border will be drawn.")]
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Visible)]
        public float BorderThickness { get => _borderThickness; set { _borderThickness = Math.Max(0, value); RefreshVisuals(); } }

        private float _borderRadius = 0;
        [Category("Modern - Appearance")]
        [Description("El radio de las esquinas del control. Si es 0, las esquinas serán cuadradas.\nThe radius of the control's corners. If 0, corners will be square.")]
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Visible)]
        public float BorderRadius
        {
            get => _borderRadius;
            set
            {
                _borderRadius = Math.Max(0, value);
                UpdateCachedClipPath();
                RefreshVisuals();
            }
        }

        private float _opacity = 1.0f;
        [Category("Modern - Appearance")]
        [Description("nivel de transparencia del control (0.0 a 1.0). \nThe transparency level of the control (0.0 to 1.0).")]
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Visible)]
        public virtual float Opacity { get => _opacity; set { _opacity = Math.Max(0, Math.Min(1, value)); ClearCaches(); RefreshVisuals(); } }
        [Category("Modern -  Transform")]
        [Description("Rotación del control en grados. \nRotation of the control in degrees.")]
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Visible)]

        public float Rotation { get => _animatedRotation; set { _animatedRotation = value; RefreshVisuals(); } }

        private float _scaleX = 1.0f; [DesignerSerializationVisibility(DesignerSerializationVisibility.Visible)][Category("Modern -  Transform")][Description("Escala del control en el eje X. \nScale of the control on the X axis.")] public float ScaleX { get => _scaleX; set { _scaleX = value; RefreshVisuals(); } }
        private float _scaleY = 1.0f; [DesignerSerializationVisibility(DesignerSerializationVisibility.Visible)][Category("Modern -  Transform")][Description("Escala del control en el eje Y. \nScale of the control on the Y axis.")] public float ScaleY { get => _scaleY; set { _scaleY = value; RefreshVisuals(); } }
        // 🔥 LAS PROPIEDADES CSS QUE FALTABAN
        private float _translateX = 0f;
        [Category("Modern -  Transform")]
        [Description("Desplazamiento visual en el eje X (Comportamiento literal CSS).")]
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Visible)]
        public float TranslateX { get => _translateX; set { _translateX = value; UpdatePhysicalBounds(); RefreshVisuals(); } }

        private float _translateY = 0f;
        [Category("Modern -  Transform")]
        [Description("Desplazamiento visual en el eje Y (Comportamiento literal CSS).")]
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Visible)]
        public float TranslateY { get => _translateY; set { _translateY = value; UpdatePhysicalBounds(); RefreshVisuals(); } }

        // 🔥 EL CEREBRO DE COMPENSACIÓN (EngineOffset)
        [Browsable(false), EditorBrowsable(EditorBrowsableState.Never)]
        protected PointF EngineOffset => _logicalBounds.IsEmpty ? PointF.Empty : new PointF(_logicalBounds.X - this.Left, _logicalBounds.Y - this.Top);

        #endregion

        // Invalidación Segura
        public void InvalidateIfVisible()
        {
            if (Visible && Width > 0 && Height > 0) Invalidate();
        }

        protected void RefreshContentArea(Rectangle rect) => Invalidate(rect);

        // Buffers de Memoria
        private SKBitmap? _skBitmap;
        private SKCanvas? _skCanvas;
        private Bitmap? _presentationBitmap;

        protected SKPath? _sharedPath;
        protected SKPaint? _sharedPaint;
        protected SKFont? _sharedFont;
        protected SKFont? _sharedBadgeFont;
        private SKRect _lastBasePathRect;
        private float _lastBasePathRadius = -1f;
        private SKShader? _cachedBaseGradientShader;
        private Color _lastBaseGradientColor1 = Color.Empty;
        private Color _lastBaseGradientColor2 = Color.Empty;
        private SKRect _lastBaseGradientRect;

        protected bool _isRenderable = false;

        // 🔥 DEBOUNCE RESTAURADO: Variables para proteger la memoria en Resize
        private DateTime _lastRebuildAttempt = DateTime.MinValue;
        private const int REBUILD_DEBOUNCE_MS = 500;

        public ModernControlBase()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.OptimizedDoubleBuffer | ControlStyles.SupportsTransparentBackColor | ControlStyles.Selectable, true);
            DoubleBuffered = true;
            BackColor = Color.Transparent;

            InitAnimations();
        }      

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);

            if (_visualNode != null)
            {
                // 🔥 FIX: durante expansión del motor, el árbol se layoutea con el tamaño LÓGICO,
                // no el físico ya inflado — evita que el pivote de scale/translate se descentre.
                float lw = (_isEngineExpanding && !_logicalBounds.IsEmpty) ? _logicalBounds.Width : Width;
                float lh = (_isEngineExpanding && !_logicalBounds.IsEmpty) ? _logicalBounds.Height : Height;
                FluentWinForms.Core.LayoutEngine.ComputeLayout(_visualNode, new RectangleF(0, 0, lw, lh));
            }

            RebuildCanvas();
            UpdateRippleBounds();
            UpdateCachedClipPath();
        }

        // Reconstrucción Híbrida Inteligente (segura)
        protected void RebuildCanvas()
        {
            if (Width <= 0 || Height <= 0) { _isRenderable = false; return; }

            bool isDesignTime = LicenseManager.UsageMode == LicenseUsageMode.Designtime;

            // 🔥 DEBOUNCE RESTAURADO: Evita recrear buffers si falló recientemente
            if (!_isRenderable && (DateTime.Now - _lastRebuildAttempt).TotalMilliseconds < REBUILD_DEBOUNCE_MS)
                return;

            _lastRebuildAttempt = DateTime.Now;

            SafeDispose(ref _presentationBitmap);
            SafeDispose(ref _skCanvas);
            SafeDispose(ref _skBitmap);

            if (isDesignTime)
            {
                // Designer host: sin Skia ni GDI — el control queda vacío en el
                // diseñador (solo se edita por código). No se cambia de motor.
                _isRenderable = false;
                RefreshVisuals();
                return;
            }

            try
            {
                _skBitmap = new SKBitmap(new SKImageInfo(Width, Height, SKColorType.Bgra8888, SKAlphaType.Premul));
                _skCanvas = new SKCanvas(_skBitmap);

                // 🔥 MAGIA DE ARQUITECTO: Mapeo de memoria directo (Zero-Copy)
                _presentationBitmap = new Bitmap(Width, Height, _skBitmap.RowBytes, PixelFormat.Format32bppPArgb, _skBitmap.GetPixels());

                _isRenderable = true;
            }
            catch (Exception ex)
            {
                Trace.TraceError($"[ModernForms Core] Falla de buffers (OOM): {ex}");
                _isRenderable = false;
                SafeDispose(ref _presentationBitmap);
                SafeDispose(ref _skCanvas);
                SafeDispose(ref _skBitmap);
            }

            UpdateCachedClipPath();
            RefreshVisuals();
        }

        protected static void SafeDispose<T>(ref T? obj) where T : class, IDisposable
        {
            try { obj?.Dispose(); }
            catch { }
            finally { obj = null; }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                // Si se libera a mitad de un arrastre, el handler recibe Canceled.
                CancelPointer();
                UnhookOverlayAttach();
                // 🔥 FIX TEMAS: Limpiamos la suscripción para evitar Memory Leaks
                AppTheme.ThemeChanged -= OnThemeChanged;
                if (_themeUpdater != null) AppTheme.ThemeChanged -= _themeUpdater;
                if (_visualNode != null) _visualNode.Children.CollectionChanged -= VisualNode_ChildrenChanged;
                UnsubscribeAllNodes();

                DisposeAnimations();
                ClearCaches();
                _visualNode?.ReleaseNativeResources();
                SafeDispose(ref _sharedPaint);
                SafeDispose(ref _sharedFont);
                SafeDispose(ref _sharedBadgeFont);
                SafeDispose(ref _sharedPath);
                _sharedRoundRect.Dispose();
                SafeDispose(ref _cachedBaseGradientShader);
                SafeDispose(ref _presentationBitmap);
                SafeDispose(ref _skCanvas);
                SafeDispose(ref _skBitmap);
                SafeDispose(ref _cachedClipPath);
                SafeDispose(ref _cachedFillPath);

                if (_paintRetryTimer != null)
                {
                    _paintRetryTimer.Stop();
                    _paintRetryTimer.Dispose();
                    _paintRetryTimer = null;
                }
            }
            base.Dispose(disposing);
        }

        public void RefreshVisuals() { InvalidateIfVisible(); NotifyGlowOverlay(); }
    }
}