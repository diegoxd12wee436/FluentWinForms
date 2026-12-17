#nullable enable
using SkiaSharp;
using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.CompilerServices;

namespace FluentWinForms.Core
{
    // ==========================================
    // ENUMS DE ESTILO (Como CSS)
    // ==========================================
    public enum AnimationEasing { Linear, EaseInOut, EaseOutBack, Spring }
    public enum FluentBorderStyle { Solid, Dashed, Dotted }
    public enum ImageFit { Fill, Contain, Cover, None }
    public enum TextDecoration { None, Underline, Strikethrough }
    public enum LayoutStyle { Absolute, VerticalStack, HorizontalStack, AutoFitGrid }
    public enum IconAlign { Center, Left, Right, Top, Bottom }
    public enum Align { Start, Center, End }
    public enum Justify { Start, Center, End, SpaceBetween, SpaceAround }

    [ToolboxItem(false)]
    [TypeConverter(typeof(ExpandableObjectConverter))]
    [DebuggerDisplay("{Id,nq} ({Layout.Width}x{Layout.Height})")]
    public sealed class RenderNode : IDisposable
    {
        [Browsable(false)] public string Id { get; init; } = Guid.NewGuid().ToString("N");
        [Browsable(false)] public bool StretchX { get; set; } = false;
        [Browsable(false)] public bool StretchY { get; set; } = false;


        [Category("1. Layout")] public RectangleF Layout { get; set; }
        [Category("1. Layout")][NotifyParentProperty(true)] public ModernPadding Padding { get; set; }
        [Category("1. Layout")][NotifyParentProperty(true)] public ModernThickness Margin { get; set; }
        [Category("1. Layout")][NotifyParentProperty(true)] public CornerRadii Corners { get; set; }
        [Category("1. Layout")][Browsable(false)] public SizeF MinSize { get; set; } = new SizeF(0, 0);
        [Category("1. Layout")][Browsable(false)] public SizeF MaxSize { get; set; } = new SizeF(0, 0);

        [Category("2. Transformación")][NotifyParentProperty(true)] public float ScaleX { get; set; } = 1.0f;
        [Category("2. Transformación")][NotifyParentProperty(true)] public float ScaleY { get; set; } = 1.0f;
        [Category("2. Transformación")][NotifyParentProperty(true)] public float Rotation { get; set; } = 0f;
        [Category("2. Transformación")][NotifyParentProperty(true)] public float TranslateX { get; set; } = 0f;
        [Category("2. Transformación")][NotifyParentProperty(true)] public float TranslateY { get; set; } = 0f;
        [Browsable(false)] public PointF TransformOrigin { get; set; } = new PointF(0.5f, 0.5f);

        [Category("3. Apariencia")][NotifyParentProperty(true)] public float Opacity { get; set; } = 1.0f;
        [Category("3. Apariencia")][NotifyParentProperty(true)] public bool IsVisible { get; set; } = true;
        [Category("3. Apariencia")][NotifyParentProperty(true)] public bool Enabled { get; set; } = true;
        [Category("3. Apariencia")][NotifyParentProperty(true)] public AnimationEasing Easing { get; set; } = AnimationEasing.EaseInOut;

        [Category("4. Capas Visuales")][DesignerSerializationVisibility(DesignerSerializationVisibility.Content)][NotifyParentProperty(true)] public BorderData Border { get; set; }
        [Category("4. Capas Visuales")][DesignerSerializationVisibility(DesignerSerializationVisibility.Content)][NotifyParentProperty(true)] public BackgroundData Background { get; set; }
        [Category("4. Capas Visuales")][DesignerSerializationVisibility(DesignerSerializationVisibility.Content)][NotifyParentProperty(true)] public ShadowData Shadow { get; set; }
        [Category("4. Capas Visuales")][DesignerSerializationVisibility(DesignerSerializationVisibility.Content)][NotifyParentProperty(true)] public AcrylicData Acrylic { get; set; }
        [Category("4. Capas Visuales")][DesignerSerializationVisibility(DesignerSerializationVisibility.Content)][NotifyParentProperty(true)] public ContentData Content { get; set; }
        [Category("4. Capas Visuales")][DesignerSerializationVisibility(DesignerSerializationVisibility.Content)][NotifyParentProperty(true)] public RippleData Ripple { get; set; }
        [Category("4. Capas Visuales")][DesignerSerializationVisibility(DesignerSerializationVisibility.Content)][NotifyParentProperty(true)] public FilterData Filters { get; set; }
        
        [Category("4. Capas Visuales")] public SweepData Sweep { get; set; } = new SweepData { IsEnabled = false };
        [Browsable(false)] public SKPicture? SvgPicture { get; set; }
        [Browsable(false)] public Color SvgTintColor { get; set; } = Color.Empty;
        [Browsable(false)] public SizeF SvgSize { get; set; }
        [Browsable(false)] public IconAlign IconPosition { get; set; } = IconAlign.Center;
        [Browsable(false)] public float IconGap { get; set; } = 8f;
        [Browsable(false)] internal SKColorFilter? _cachedSvgTint;
        [Browsable(false)] internal Color _lastSvgTintColor = Color.Empty;
        [Category("4. Capas Visuales")][NotifyParentProperty(true)] public BadgeData Badge { get; set; }

        [Category("5. Contenedor")][NotifyParentProperty(true)] public LayoutStyle LayoutMode { get; set; } = LayoutStyle.Absolute;
        [Category("5. Contenedor")][NotifyParentProperty(true)] public float Spacing { get; set; } = 0f;
        [Category("5. Contenedor")][NotifyParentProperty(true)] public float GridMinColumnWidth { get; set; } = 200f;
        [Category("5. Contenedor")][NotifyParentProperty(true)] public Align AlignItems { get; set; } = Align.Start;
        [Category("5. Contenedor")][NotifyParentProperty(true)] public Justify JustifyContent { get; set; } = Justify.Start;

        [Browsable(false)] public ObservableCollection<RenderNode> Children { get; } = new RenderNodeChildren();

        /// <summary>
        /// Colección que libera solo cachés reconstruibles de los nodos que
        /// salen del árbol. No toca SvgPicture ni datos públicos: el nodo puede
        /// reinsertarse y se re-bakea en el siguiente paint.
        /// </summary>
        private sealed class RenderNodeChildren : ObservableCollection<RenderNode>
        {
            protected override void ClearItems()
            {
                var old = new RenderNode[Count];
                CopyTo(old, 0);
                base.ClearItems();
                foreach (var node in old)
                {
                    // Un handler pudo reinsertarlo durante CollectionChanged.
                    if (!Contains(node)) node.ReleaseReconstructibleCaches();
                }
            }

            protected override void RemoveItem(int index)
            {
                RenderNode node = this[index];
                base.RemoveItem(index);
                if (!Contains(node)) node.ReleaseReconstructibleCaches();
            }

            protected override void SetItem(int index, RenderNode item)
            {
                RenderNode old = this[index];
                base.SetItem(index, item);
                if (!ReferenceEquals(old, item) && !Contains(old))
                    old.ReleaseReconstructibleCaches(item);
            }
        }

        [Browsable(false)] public VisualStateOverrides HoverState;
        [Browsable(false)] public VisualStateOverrides PressState;
        [Browsable(false)] public VisualStateOverrides DisabledState;

        [Browsable(false)] public bool IsHovered { get; set; }
        [Browsable(false)] public bool IsPressed { get; set; }
        [Browsable(false)] public float HoverProgress { get; set; } = 0f;
        [Browsable(false)] public float PressProgress { get; set; } = 0f;
        [Browsable(false)] public float AnimatedScale { get; set; } = 1.0f;
        [Browsable(false)] internal SKImageFilter? _cachedShadowFilter;
        [Browsable(false)] internal SKImage? _cachedShadowImage;
        // La sombra se hornea como máscara blanca (independiente del estado):
        // el color se aplica al dibujar con este filtro, así hover/press
        // interpolan el halo sin rehornear la imagen.
        [Browsable(false)] internal SKPaint? _cachedShadowPaint;
        [Browsable(false)] internal SKColorFilter? _cachedShadowTintFilter;
        [Browsable(false)] internal Color _lastShadowTint = Color.Empty;
        [Browsable(false)] internal float _lastShadowRadius = -1f;
        [Browsable(false)] internal float _lastShadowDpiScale = -1f;
        [Browsable(false)] internal float _lastShadowOffsetX = float.MinValue;
        [Browsable(false)] internal float _lastShadowOffsetY = float.MinValue;
        [Browsable(false)] internal float _lastShadowImagePadLeft;
        [Browsable(false)] internal float _lastShadowImagePadTop;
        [Browsable(false)] internal float _lastShadowRectWidth = -1f;
        [Browsable(false)] internal float _lastShadowRectHeight = -1f;
        [Browsable(false)] internal CornerRadii _lastShadowCorners = new CornerRadii(-1f);
        [Browsable(false)] internal SKImage? _cachedContentImage;
        [Browsable(false)] internal Image? _lastContentImageRef;
        [Browsable(false)] internal SKPaint? _cachedAcrylicTintPaint;
        [Browsable(false)] internal SKShader? _cachedGradientShader;
        [Browsable(false)] internal SKPaint? _cachedSweepPaint;
        [Browsable(false)] internal SKPaint? _cachedOpacityPaint;
        // Ripple: paint y clip reutilizados (antes se creaban por frame).
        [Browsable(false)] internal SKPath? _cachedSweepClip;
        [Browsable(false)] internal SKRect _lastSweepClipRect;
        [Browsable(false)] internal CornerRadii _lastSweepClipCorners = new CornerRadii(-1f);
        [Browsable(false)] internal SKPath? _cachedChildrenClip;
        [Browsable(false)] internal SKRect _lastChildrenClipRect;
        [Browsable(false)] internal CornerRadii _lastChildrenClipCorners = new CornerRadii(-1f);
        [Browsable(false)] internal SKPaint? _cachedRipplePaint;
        [Browsable(false)] internal SKPath? _cachedRippleClip;
        [Browsable(false)] internal SKRect _lastRippleClipRect;
        [Browsable(false)] internal CornerRadii _lastRippleClipCorners = new CornerRadii(-1f);
        [Browsable(false)] internal Color _lastGradientColor1 = Color.Empty;
        [Browsable(false)] internal Color _lastGradientColor2 = Color.Empty;
        [Browsable(false)] internal SKRect _lastGradientRect;
        [Browsable(false)] internal float _lastGradientAngle = float.NaN;
        [Browsable(false)] internal SKPaint? _cachedAcrylicGlowPaint;
        [Browsable(false)] internal Color _lastAcrylicTintColor = Color.Empty;
        [Browsable(false)] internal SKPath? _cachedAcrylicClipPath;
        [Browsable(false)] internal SKRect _lastAcrylicRect;
        [Browsable(false)] internal CornerRadii _lastAcrylicCorners = new CornerRadii(-1f);
        [Browsable(false)] internal SKImageFilter? _cachedFilterImageFilter;
        [Browsable(false)] internal SKColorFilter? _cachedFilterColorFilterOnly;
        [Browsable(false)] internal float _lastFilterBlur = -1f;
        [Browsable(false)] internal float _lastFilterGrayscale = -1f;
        [Browsable(false)] internal float _lastFilterBrightness = -1f;
        [Browsable(false)] internal float _lastFilterContrast = -1f;
        /// <summary>Libera los recursos nativos del nodo (idempotente).</summary>
        public void Dispose() => ReleaseNativeResources();

        private void ReleaseCachesLocal()
        {
            _cachedShadowFilter?.Dispose();
            _cachedShadowFilter = null;
            _cachedShadowImage?.Dispose();
            _cachedShadowImage = null;
            _cachedShadowPaint?.Dispose();
            _cachedShadowPaint = null;
            _cachedShadowTintFilter?.Dispose();
            _cachedShadowTintFilter = null;
            _lastShadowTint = Color.Empty;
            _cachedSvgTint?.Dispose();
            _cachedSvgTint = null;
            _cachedContentImage?.Dispose();
            _cachedContentImage = null;
            _lastContentImageRef = null;
            _cachedGradientShader?.Dispose();
            _cachedGradientShader = null;
            _cachedSweepPaint?.Dispose();
            _cachedSweepPaint = null;
            _cachedOpacityPaint?.Dispose();
            _cachedOpacityPaint = null;
            _cachedRipplePaint?.Dispose();
            _cachedRipplePaint = null;
            _cachedRippleClip?.Dispose();
            _cachedRippleClip = null;
            _cachedSweepClip?.Dispose();
            _cachedSweepClip = null;
            _cachedChildrenClip?.Dispose();
            _cachedChildrenClip = null;
            _cachedAcrylicTintPaint?.Dispose();
            _cachedAcrylicTintPaint = null;
            _cachedAcrylicGlowPaint?.Dispose();
            _cachedAcrylicGlowPaint = null;
            _cachedAcrylicClipPath?.Dispose();
            _cachedAcrylicClipPath = null;
            _cachedFilterImageFilter?.Dispose();
            _cachedFilterImageFilter = null;
            _cachedFilterColorFilterOnly?.Dispose();
            _cachedFilterColorFilterOnly = null;
        }

        /// <summary>
        /// Libera cachés reconstruibles de este nodo y sus hijos, salvo el
        /// subárbol <paramref name="except"/> (p. ej. un hijo promovido a root).
        /// Conserva SvgPicture y datos públicos para permitir reinsertar.
        /// </summary>
        internal void ReleaseReconstructibleCaches(RenderNode? except = null)
        {
            if (ReferenceEquals(this, except)) return;
            ReleaseCachesLocal();
            for (int i = 0; i < Children.Count; i++)
                Children[i].ReleaseReconstructibleCaches(except);
        }

        /// <summary>
        /// Libera todo, incluido SvgPicture y el subárbol, salvo <paramref name="except"/>.
        /// Se usa cuando el árbol se descarta definitivamente (VisualNode/Dispose).
        /// </summary>
        internal void ReleaseNativeResources(RenderNode? except = null)
        {
            if (ReferenceEquals(this, except)) return;
            ReleaseCachesLocal();
            SvgPicture?.Dispose();
            SvgPicture = null;
            for (int i = 0; i < Children.Count; i++)
                Children[i].ReleaseNativeResources(except);
        }

        public void ClearSvg()
        {
            _cachedSvgTint?.Dispose();
            _cachedSvgTint = null;
            SvgPicture?.Dispose();
            SvgPicture = null;
        }

        // 🔥 CABLES CONECTADOS
        [Browsable(false)] public Action<RenderNode>? OnClickAction { get; set; }
        [Browsable(false)] public Action<RenderNode>? OnHoverAction { get; set; }
        [Browsable(false)] public Action<RenderNode>? OnHoverEnterAction { get; set; }
        [Browsable(false)] public Action<RenderNode>? OnHoverLeaveAction { get; set; }

        /// <summary>
        /// EN: Custom Skia drawing for this node, in DIPs and clipped to its rect.
        /// ES: Dibujo Skia propio de este nodo, en DIPs y recortado a su rect.
        /// </summary>
        [Browsable(false)] public Action<FluentDrawContext>? DrawAction { get; set; }

        /// <summary>
        /// EN: When set, only points accepted by the predicate are hits (local DIPs).
        /// ES: Si se define, solo los puntos aceptados por el predicado son impacto (DIPs locales).
        /// </summary>
        [Browsable(false)] public Func<PointF, bool>? HitTestPredicate { get; set; }

        /// <summary>
        /// EN: Pointer events for this node. Null keeps the classic click-only behavior.
        /// ES: Eventos de puntero de este nodo. Null mantiene el clic clásico.
        /// </summary>
        [Browsable(false)] public Action<FluentPointerEvent>? PointerHandler { get; set; }

        /// <summary>
        /// EN: Draws <see cref="DrawAction"/> after the children instead of before the text.
        /// ES: Dibuja <see cref="DrawAction"/> después de los hijos en vez de antes del texto.
        /// </summary>
        [Browsable(false)] public bool DrawOverChildren { get; set; }

        public RenderNode()
        {
            Padding = new ModernPadding(0);
            Corners = new CornerRadii(0);
            Border = new BorderData { Thickness = new ModernThickness(0), NormalColor = Color.Transparent, FocusColor = Color.Transparent, Style = FluentBorderStyle.Solid };
            Background = new BackgroundData { Color1 = Color.Transparent, Color2 = Color.Transparent, IsGradient = false };
            Shadow = new ShadowData { Color = Color.Transparent, Radius = 0, OffsetX = 0, OffsetY = 0 };
            Acrylic = new AcrylicData { TintColor = Color.FromArgb(40, 255, 255, 255), BlurRadius = 15, Downsample = 3 };
            Filters = new FilterData { Brightness = 1f, Contrast = 1f, Grayscale = 0f, Blur = 0f };
            Content = new ContentData { Text = string.Empty, FontSize = 12f, TextColor = Color.Black, FontFamily = "Segoe UI", ImageOpacity = 1f, HorizontalAlignment = StringAlignment.Center, VerticalAlignment = StringAlignment.Center, Decoration = TextDecoration.None, ImageFit = ImageFit.Cover };
            Ripple = new RippleData { Color = Color.FromArgb(60, 0, 0, 0) };
        }

        public int GetVisualCacheHash() { return RuntimeHelpers.GetHashCode(this); }
    }

    // ==========================================
    // 🧱 ESTRUCTURAS DE DATOS Y ESTADOS (Zero-Alloc)
    // ==========================================
    public struct VisualStateOverrides
    {
        public BackgroundData? Background;
        public BorderData? Border;
        public ShadowData? Shadow;
        public float? Scale;
        public float? Opacity;
        public Color? TextColor;   // 🆕 color de texto interpolado
        public float? TranslateX;  // 🆕 traslación en estado
        public float? TranslateY;  // 🆕
        public float? Grayscale;  // 🆕
        public float? Brightness; // 🆕
        public Color? IconColor;  // 🆕 tinte del ícono en hover/press
    }
    [TypeConverter(typeof(ExpandableObjectConverter))]
    public struct BadgeData
    {
        [NotifyParentProperty(true)] public bool IsVisible { get; set; }
        [NotifyParentProperty(true)] public string Text { get; set; }
        [NotifyParentProperty(true)] public Color Background { get; set; }
        [NotifyParentProperty(true)] public Color TextColor { get; set; }
        [NotifyParentProperty(true)] public double Size { get; set; }
        [NotifyParentProperty(true)] public double OffsetX { get; set; }
        [NotifyParentProperty(true)] public double OffsetY { get; set; }
    }

    [TypeConverter(typeof(ExpandableObjectConverter))]
    public struct FilterData
    {
        [NotifyParentProperty(true)] public float Brightness { get; set; }
        [NotifyParentProperty(true)] public float Contrast { get; set; }
        [NotifyParentProperty(true)] public float Grayscale { get; set; }
        [NotifyParentProperty(true)] public float Blur { get; set; }
    }

    [TypeConverter(typeof(ExpandableObjectConverter))]
    public struct ModernThickness
    {
        [NotifyParentProperty(true)] public float Top { get; set; }
        [NotifyParentProperty(true)] public float Right { get; set; }
        [NotifyParentProperty(true)] public float Bottom { get; set; }
        [NotifyParentProperty(true)] public float Left { get; set; }
        public ModernThickness(float all) { Top = Right = Bottom = Left = all; }
        public ModernThickness(float vertical, float horizontal) { Top = Bottom = vertical; Left = Right = horizontal; }
        public ModernThickness(float top, float right, float bottom, float left) { Top = top; Right = right; Bottom = bottom; Left = left; }
    }

    [TypeConverter(typeof(ExpandableObjectConverter))]
    public struct ModernPadding
    {
        [NotifyParentProperty(true)] public float Left { get; set; }
        [NotifyParentProperty(true)] public float Top { get; set; }
        [NotifyParentProperty(true)] public float Right { get; set; }
        [NotifyParentProperty(true)] public float Bottom { get; set; }
        public ModernPadding(float all) { Left = Top = Right = Bottom = all; }
        public ModernPadding(float l, float t, float r, float b) { Left = l; Top = t; Right = r; Bottom = b; }
    }

    [TypeConverter(typeof(ExpandableObjectConverter))]
    public struct CornerRadii
    {
        [NotifyParentProperty(true)] public float TopLeft { get; set; }
        [NotifyParentProperty(true)] public float TopRight { get; set; }
        [NotifyParentProperty(true)] public float BottomRight { get; set; }
        [NotifyParentProperty(true)] public float BottomLeft { get; set; }
        public CornerRadii(float all) { TopLeft = TopRight = BottomRight = BottomLeft = all; }
        public CornerRadii(float tl, float tr, float br, float bl) { TopLeft = tl; TopRight = tr; BottomRight = br; BottomLeft = bl; }
    }

    [TypeConverter(typeof(ExpandableObjectConverter))]
    public struct BorderData
    {
        [NotifyParentProperty(true)] public ModernThickness Thickness { get; set; }
        [NotifyParentProperty(true)] public Color NormalColor { get; set; }
        [NotifyParentProperty(true)] public Color FocusColor { get; set; }
        [NotifyParentProperty(true)] public FluentBorderStyle Style { get; set; }
    }

    [TypeConverter(typeof(ExpandableObjectConverter))]
    public struct BackgroundData
    {
        [NotifyParentProperty(true)] public Color Color1 { get; set; }
        [NotifyParentProperty(true)] public Color Color2 { get; set; }
        [NotifyParentProperty(true)] public Color HoverColor { get; set; }
        [NotifyParentProperty(true)] public Color PressColor { get; set; }
        [NotifyParentProperty(true)] public bool IsGradient { get; set; }
        [NotifyParentProperty(true)] public float GradientAngle { get; set; }
    }

    [TypeConverter(typeof(ExpandableObjectConverter))]
    public struct ShadowData
    {
        [NotifyParentProperty(true)] public Color Color { get; set; }
        [NotifyParentProperty(true)] public float Radius { get; set; }
        [NotifyParentProperty(true)] public float OffsetX { get; set; }
        [NotifyParentProperty(true)] public float OffsetY { get; set; }
    }

    public enum AcrylicQuality { Auto = 0, High = 1, Low = 2 }

    [TypeConverter(typeof(ExpandableObjectConverter))]
    public struct AcrylicData
    {
        [NotifyParentProperty(true)] public bool IsEnabled { get; set; }
        [NotifyParentProperty(true)] public Color TintColor { get; set; }
        [NotifyParentProperty(true)] public int BlurRadius { get; set; }
        [NotifyParentProperty(true)] public int Downsample { get; set; }
        [NotifyParentProperty(true)] public AcrylicQuality Quality { get; set; }
    }

    [TypeConverter(typeof(ExpandableObjectConverter))]
    public struct ContentData
    {
        [NotifyParentProperty(true)] public string Text { get; set; }
        [NotifyParentProperty(true)] public float FontSize { get; set; }
        [NotifyParentProperty(true)] public Color TextColor { get; set; }
        [NotifyParentProperty(true)] public string FontFamily { get; set; }
        [NotifyParentProperty(true)] public bool IsBold { get; set; }
        [NotifyParentProperty(true)] public bool IsItalic { get; set; } // 🔥 EL FIX: se me habia olvidado XDDD
        [NotifyParentProperty(true)] public StringAlignment HorizontalAlignment { get; set; }
        [NotifyParentProperty(true)] public StringAlignment VerticalAlignment { get; set; }
        [NotifyParentProperty(true)] public bool WordWrap { get; set; }
        [NotifyParentProperty(true)] public bool Trimming { get; set; }
        [NotifyParentProperty(true)] public TextDecoration Decoration { get; set; }
        [Browsable(false)] public Image? Image { get; set; }
        [NotifyParentProperty(true)] public float ImageOpacity { get; set; }
        [NotifyParentProperty(true)] public ImageFit ImageFit { get; set; }
    }

    [TypeConverter(typeof(ExpandableObjectConverter))]
    public struct RippleData
    {
        [NotifyParentProperty(true)] public Color Color { get; set; }
        [NotifyParentProperty(true)] public float Radius { get; set; }
        [NotifyParentProperty(true)] public float Opacity { get; set; }
        [Browsable(false)] public PointF Center { get; set; }
        [Browsable(false)] public bool IsActive { get; set; }
    }
    
    [TypeConverter(typeof(ExpandableObjectConverter))]
    public struct SweepData
    {
        [NotifyParentProperty(true)] public bool IsEnabled { get; set; }
        [NotifyParentProperty(true)] public Color ThemeColor { get; set; }
        [NotifyParentProperty(true)] public Color TextHoverColor { get; set; }
    }
}