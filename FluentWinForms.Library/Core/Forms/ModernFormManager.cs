#nullable enable
#pragma warning disable CA1416
#pragma warning disable IDE0090
#pragma warning disable IDE0028
#pragma warning disable CA1051

using Microsoft.Win32;
using SkiaSharp;
using SkiaSharp.Views.Desktop;
using System;
using System.Buffers;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace FluentWinForms.Core
{
    public enum FormBackdropType
    {
        None = 0,
        Blur = 1,     // Blur nativo DWM en Win11; GPU custom en Win10/fallback
        Acrylic = 3   // Blur + tinte acrylic oscuro (Nativo DWM)
    }

    public static class WindowsVersionHelper
    {
        private static int? _cachedBuild;

        public static int GetBuildNumber()
        {
            if (_cachedBuild.HasValue) return _cachedBuild.Value;
            try
            {
                using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
                if (key != null)
                {
                    string? buildStr = key.GetValue("CurrentBuild") as string ?? key.GetValue("CurrentBuildNumber") as string;
                    if (!string.IsNullOrEmpty(buildStr) && int.TryParse(buildStr, out int build))
                    {
                        _cachedBuild = build;
                        return build;
                    }
                }
            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"WindowsVersionHelper: {ex.Message}"); }
            _cachedBuild = Environment.OSVersion.Version.Build;
            return _cachedBuild.Value;
        }

        public static bool IsWindows11OrGreater() => GetBuildNumber() >= 22000;
        public static bool IsWindows10OrGreater() => GetBuildNumber() >= 10240;
    }

    [ToolboxItem(true)]
    [DesignTimeVisible(true)]
    [ToolboxBitmap(typeof(Form))]
    [Description("Gestor avanzado del Formulario: Motor Inteligente, Acrílico Multi-SO y bordes Skia HD.")]
    public class ModernFormManager : Component
    {
        // Registro form -> manager para que el overlay de glow pueda saber si
        // el form está en BackdropType.None. En None el halo se dibuja dentro
        // del HWND expandido (como en 1710be2); el overlay solo se usa cuando
        // hay backdrop (Blur/Acrylic), donde su cola extra no se ve como caja.
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Form, ModernFormManager> Managers = new();

        internal static FormBackdropType? GetBackdropType(Form? form)
        {
            if (form == null) return null;
            return Managers.TryGetValue(form, out ModernFormManager? manager)
                ? manager._backdropType
                : null;
        }

        private Form? _targetForm;
        private Control? _dragControl;
        private double _originalOpacity = 1.0;

        private Bitmap? _desktopAcrylicCache;
        private bool _disposed;
        private bool _fakeDpiScheduled;
        private System.Windows.Forms.Timer? _fakeDpiTimer;

        [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);
        [DllImport("gdi32.dll")] private static extern int GetDeviceCaps(IntPtr hdc, int index);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern bool EnumDisplaySettings(string? lpszDeviceName, int iModeNum, ref DEVMODE lpDevMode);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct DEVMODE
        {
            private const int CCHDEVICENAME = 32;
            private const int CCHFORMNAME = 32;

            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = CCHDEVICENAME)]
            public string? dmDeviceName;
            public short dmSpecVersion;
            public short dmDriverVersion;
            public short dmSize;
            public short dmDriverExtra;
            public int dmFields;
            public int dmPositionX;
            public int dmPositionY;
            public int dmDisplayOrientation;
            public int dmDisplayFixedOutput;
            public short dmColor;
            public short dmDuplex;
            public short dmYResolution;
            public short dmTTOption;
            public short dmCollate;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = CCHFORMNAME)]
            public string? dmFormName;
            public short dmLogPixels;
            public int dmBitsPerPel;
            public int dmPelsWidth;
            public int dmPelsHeight;
            public int dmDisplayFlags;
            public int dmDisplayFrequency;
            public int dmICMMethod;
            public int dmICMIntent;
            public int dmMediaType;
            public int dmDitherType;
            public int dmReserved1;
            public int dmReserved2;
            public int dmPanningWidth;
            public int dmPanningHeight;
        }

        /// <summary>
        /// Nombre del dispositivo del monitor donde está el form (o del
        /// primario si aún no hay handle). Se usa para consultar SU refresco,
        /// no el del monitor primario.
        /// </summary>
        private static string? GetMonitorDeviceName(IntPtr hwnd)
        {
            try
            {
                Screen? screen = hwnd != IntPtr.Zero ? Screen.FromHandle(hwnd) : Screen.PrimaryScreen;
                return screen?.DeviceName;
            }
            catch { return null; }
        }

        /// <summary>
        /// Refresco real del monitor indicado en Hz (60, 120, 144...). Se usa
        /// para que el modo normal actualice el backdrop al ritmo de la
        /// pantalla donde está la ventana, no al del monitor primario.
        /// </summary>
        private static int GetDisplayRefreshRate(string? deviceName)
        {
            try
            {
                const int ENUM_CURRENT_SETTINGS = -1;
                var dm = new DEVMODE { dmSize = (short)Marshal.SizeOf<DEVMODE>() };
                if (EnumDisplaySettings(deviceName, ENUM_CURRENT_SETTINGS, ref dm) &&
                    dm.dmDisplayFrequency > 1)
                    return dm.dmDisplayFrequency;

                // Fallback: DC del primario (EnumDisplaySettings puede fallar
                // con algunos drivers; mejor una cadencia válida que 0).
                const int VREFRESH = 116;
                IntPtr dc = GetDC(IntPtr.Zero);
                if (dc != IntPtr.Zero)
                {
                    try
                    {
                        int hz = GetDeviceCaps(dc, VREFRESH);
                        if (hz > 1) return hz;
                    }
                    finally { ReleaseDC(IntPtr.Zero, dc); }
                }
            }
            catch { }
            return 60;
        }
        private readonly object _backdropLock = new object();
        private ModernFormOverlay? _overlayWindow;

        // 🔥 NUESTRO MOTOR GPU
        private Direct2DBlurHelper? _d2dBlurHelper;
        private FormMessageHook? _formHook; // 🔥 INYECCIÓN: Hook del Compositor
        private string? _lastMonitorDevice;

        private int _borderRadius = 12;
        private FormBackdropType _backdropType = FormBackdropType.None;
        private bool _autoSetBlackBackground = true;

        // Fondo original del form: se restaura al salir de Blur/Acrylic para
        // no dejar el formulario negro cuando ya no hay backdrop.
        private Color _originalBackColor = Color.Empty;
        private Color _originalTransparencyKey = Color.Empty;
        private bool _hasOriginalBackground;

        // Backdrop CPU expuesto como BackgroundImage del form para que los
        // controles hijos pinten blur en sus zonas transparentes (Bug A).
        private Bitmap? _blurBackdropBitmap;
        // Imagen de fondo del usuario: en Blur nativo hay que retirarla para
        // que se vea el vidrio de DWM, y en el custom el frame la sustituye.
        // Se devuelve con su layout al salir del modo.
        private Image? _savedBackgroundImage;
        private ImageLayout _savedBackgroundImageLayout = ImageLayout.Tile;
        private bool _savedBackgroundImageLayoutSet;
        // Coalescer de frames: el worker puede producir a 120 Hz, pero la UI
        // solo aplica el más reciente. Sin esto, un BeginInvoke por frame
        // inunda el message loop y WM_PAINT (prioridad baja) muere de hambre.
        // Píxeles y tamaño van juntos: si se publicaran como campos separados,
        // un resize entre el intercambio y la lectura podía aplicar un frame
        // con dimensiones de otro.
        private sealed class BlurFrame
        {
            public BlurFrame(byte[] pixels, int width, int height)
            {
                Pixels = pixels;
                Width = width;
                Height = height;
            }

            public byte[] Pixels { get; }
            public int Width { get; }
            public int Height { get; }
        }

        private BlurFrame? _pendingBlurFrame;
        private int _blurApplyScheduled;
        private bool _backdropLogged;
        private bool _compositionDumped;
        private int _backdropFrames;
        private long _backdropFpsWindowStart;

        public ModernFormManager() { }
        public ModernFormManager(IContainer container) { container?.Add(this); }

        /// <summary>
        /// Libera el overlay del form actual. Se usa al reasignar TargetForm y
        /// al morir el manager: antes el setter creaba uno nuevo sin soltar el
        /// anterior, dejando una ventana flotante huérfana.
        /// </summary>
        private void DisposeOverlay()
        {
            if (_overlayWindow == null) return;
            try { _overlayWindow.Dispose(); } catch { }
            _overlayWindow = null;
            // El bitmap ya empujado pertenece a la ventana liberada.
            _overlayBitmapPushed = false;
        }

        /// <summary>
        /// Oculta el overlay cuando ya no hay borde que mostrar. Su superficie
        /// layered conserva el último bitmap compuesto, así que soltar la caché
        /// no basta: hay que ocultar la ventana para que no quede pegado.
        /// </summary>
        private void ClearPushedBorder()
        {
            if (_overlayWindow is { IsDisposed: false })
                _overlayWindow.ClearSkiaBitmapForOverlay();
            _overlayBitmapPushed = false;

            // Sin borde no hace falta retener el ARGB de toda la ventana
            // (~33 MB a 4K). El próximo paint lo reconstruye si vuelve.
            SafeDispose(ref _borderPresentationBitmap);
            SafeDispose(ref _skBorderBitmap);
        }

        /// <summary>
        /// Marca el borde cacheado como no vigente. El próximo paint lo
        /// reconstruye y lo vuelve a empujar al overlay. Con el form oculto no
        /// habrá paint hasta mostrarlo, así que se descarta la superficie para
        /// no enseñar un borde viejo al reaparecer.
        /// </summary>
        private void InvalidateCachedBorder()
        {
            _lastWidth = 0;
            _lastHeight = 0;
            _lastRadius = -1;
            _lastScale = 0f;
            _lastBackdrop = FormBackdropType.None;
            _lastBackColorArgb = 0;
            _overlayBitmapPushed = false;

            if (_targetForm is { Visible: false } && _overlayWindow is { IsDisposed: false })
                _overlayWindow.ClearSkiaBitmapForOverlay();
        }

        private void UnsubscribeTargetForm()
        {
            if (_targetForm == null) return;

            // Si este manager cambió el fondo del form, devolverlo antes de
            // soltarlo (reasignación o dispose del componente).
            try { RestoreOriginalFormBackground(); } catch { }
            // El title bar se decidió con el fondo negro de Blur/Acrylic:
            // recalcularlo con el fondo restaurado antes de desuscribirse.
            ApplyTitleBarTheme();

            Managers.Remove(_targetForm);
            try
            {
                _targetForm.ResizeBegin -= TargetForm_ResizeBegin;
                _targetForm.ResizeEnd -= TargetForm_ResizeEnd;
                _targetForm.HandleCreated -= TargetForm_HandleCreated;
                _targetForm.MouseDown -= AutoDrag_MouseDown;
                _targetForm.Resize -= TargetForm_Resize;
                _targetForm.Paint -= TargetForm_Paint_Hybrid;
                _targetForm.Paint -= TargetForm_PaintDesktopAcrylic;
                _targetForm.DpiChanged -= TargetForm_DpiChanged;
                _targetForm.BackColorChanged -= TargetForm_BackColorChanged;

                // 🔥 INYECCIÓN: Limpieza de motor Blur
                _targetForm.Activated -= TargetForm_Activated;
                _targetForm.Deactivate -= TargetForm_Deactivate;
                _formHook?.Dispose();
                _formHook = null;
                // Cortar el worker ANTES de limpiar el backdrop: si el worker
                // encola un frame en este hueco, se aplicaría al form nuevo
                // después de la reasignación. El orden Stop → sink es el que
                // documenta Direct2DBlurHelper.
                _d2dBlurHelper?.Stop();
                _d2dBlurHelper?.SetBackdropSink(null);
                ClearBlurBackdrop();
                SafeDispose(ref _d2dBlurHelper);
            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"UnsubscribeTargetForm: {ex.Message}"); }

            // Fuera del try: aunque falle una desuscripción, el material nativo
            // (Acrylic incluido) debe retirarse del form anterior. El Blur ya
            // lo hace ClearBlurBackdrop; esto cubre accent + márgenes + backdrop.
            if (_appliedMaterial != AppliedMaterial.None)
            {
                try { DisableNativeBlur(); } catch { }
            }

            // Fuera del try: aunque falle una desuscripción, el overlay y las
            // cachés deben quedar limpios antes de asignar el form nuevo.
            DisposeOverlay();
            _lastWidth = 0;
            _lastHeight = 0;
            _lastRadius = -1;
            _lastScale = 0f;
            _lastBackdrop = FormBackdropType.None;
            _lastBackColorArgb = 0;
        }

        [Category("Modern Form")]
        public Form? TargetForm
        {
            get => _targetForm;
            set
            {
                if (_disposed) return;
                UnsubscribeTargetForm();
                _targetForm = value;
                // El fondo original se captura en UpdateFormBackground, cuando
                // el handle ya existe: el diseñador asigna TargetForm antes que
                // BackColor y aquí todavía valdría el color por defecto.
                _hasOriginalBackground = false;
                if (_targetForm != null)
                {
                    // Un form solo puede tener un manager activo. Remove+Add
                    // evita la excepción de clave duplicada si se reasigna.
                    Managers.Remove(_targetForm);
                    Managers.Add(_targetForm, this);
                    // Re-evaluar siempre: el manager pudo asignarse después de
                    // crear los controles y el backdrop pudo cambiar entre
                    // ambos momentos.
                    ModernGlowOverlay.Refresh(_targetForm);
                }

                if (_targetForm != null)
                {
                    _targetForm.ResizeBegin += TargetForm_ResizeBegin;
                    _targetForm.ResizeEnd += TargetForm_ResizeEnd;
                    _targetForm.MouseDown += AutoDrag_MouseDown;
                    _targetForm.Resize += TargetForm_Resize;
                    _targetForm.Paint += TargetForm_Paint_Hybrid;
                    _targetForm.DpiChanged += TargetForm_DpiChanged;
                    _targetForm.BackColorChanged += TargetForm_BackColorChanged;

                    // 🔥 INYECCIÓN: Conexión inteligente del motor Blur
                    _targetForm.Activated += TargetForm_Activated;
                    _targetForm.Deactivate += TargetForm_Deactivate;
                    _formHook = new FormMessageHook(_targetForm, this);

                    if (!DesignMode)
                    {
                        _overlayWindow = new ModernFormOverlay(_targetForm);
                    }

                    // Siempre suscrito: si el HWND se recrea (ShowInTaskbar,
                    // RightToLeft, FormBorderStyle...), el material nativo de
                    // DWM hay que volver a aplicarlo al handle nuevo.
                    _targetForm.HandleCreated += TargetForm_HandleCreated;
                    if (_targetForm.IsHandleCreated)
                    {
                        ApplyModernEffects();
                        InvalidateCachedBorder();
                        _targetForm.Invalidate();
                    }
                }
            }
        }

        [Category("Modern Form")]
        public bool EnableDrag { get; set; } = true;

        [Category("Modern Form")]
        public Control? DragControl
        {
            get => _dragControl;
            set
            {
                if (_dragControl != null) _dragControl.MouseDown -= AutoDrag_MouseDown;
                _dragControl = value;
                if (_dragControl != null) _dragControl.MouseDown += AutoDrag_MouseDown;
            }
        }

        [Category("Modern Form - Animation")]
        public double DragOpacity { get; set; } = 1.0;

        private Color _borderColor = Color.FromArgb(40, 255, 255, 255);
        [Category("Modern Form - Visuals")]
        public Color BorderColor
        {
            get => _borderColor;
            set
            {
                _borderColor = value;
                InvalidateCachedBorder();
                if (DesignMode) _targetForm?.Refresh();
                else _targetForm?.Invalidate();
            }
        }

        private float _borderThickness = 0f;
        [Category("Modern Form - Visuals")]
        public float BorderThickness
        {
            get => _borderThickness;
            set
            {
                _borderThickness = Math.Max(0, value);
                InvalidateCachedBorder();
                if (DesignMode) _targetForm?.Refresh();
                else _targetForm?.Invalidate();
            }
        }

        [Category("Modern Form - Visuals")]
        [RefreshProperties(RefreshProperties.All)]
        public FormBackdropType BackdropType
        {
            get => _backdropType;
            set
            {
                bool wasNone = _backdropType == FormBackdropType.None;
                _backdropType = value;
                bool isNone = _backdropType == FormBackdropType.None;

                if (_backdropType != FormBackdropType.Blur)
                {
                    _d2dBlurHelper?.Stop();
                    _d2dBlurHelper?.SetBackdropSink(null);
                    ClearBlurBackdrop();
                }

                UpdateFormBackground();
                ApplyModernEffects();
                // Solo al cruzar None<->backdrop: en None el overlay se apaga
                // y el HWND vuelve a expandirse para dibujar el halo completo.
                if (wasNone != isNone)
                    ModernGlowOverlay.Refresh(_targetForm);
                InvalidateCachedBorder();
                if (DesignMode)
                {
                    _targetForm?.Refresh();
                    TypeDescriptor.Refresh(this);
                }
                else _targetForm?.Invalidate();
            }
        }

        [Browsable(false)]
        [DefaultValue(true)]
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        [Description("Automático: usa negro cuando el backdrop lo necesita (Blur siempre; Acrylic en Win11). " +
                     "Ponlo en false por código para conservar el BackColor original en Acrylic.")]
        public bool AutoSetBlackBackground
        {
            get => _autoSetBlackBackground;
            set { _autoSetBlackBackground = value; UpdateFormBackground(); }
        }

        [Category("Modern Form - Visuals")]
        public int BorderRadius
        {
            get => _borderRadius;
            set
            {
                // El radio se guarda tal cual: el recorte a la ventana se hace
                // al dibujar (GetEffectiveBorderRadius). Antes se mutaba aquí
                // y el valor del diseñador se perdía para siempre.
                _borderRadius = Math.Max(0, value);
                InvalidateCachedBorder();
                ApplyCustomRegion();
                if (DesignMode) _targetForm?.Refresh();
                else _targetForm?.Invalidate();
            }
        }

        /// <summary>
        /// Diagnóstico: el Blur actual usa el material nativo de DWM (Win11).
        /// En ese modo no hay BackgroundImage ni motor GPU custom.
        /// </summary>
        [Browsable(false)]
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public bool IsNativeBlurActive => _nativeBlurActive;

        private System.Windows.Forms.Timer? _moveWatchdogTimer;
        private bool _moveWatchdogActive;
        private bool _moveWatchdogArmed;
        private bool _inMoveLoop;

        // Material nativo realmente aplicado al HWND. Permite retirarlo al
        // cambiar de backdrop: antes solo se limpiaba el Blur nativo, así que
        // Acrylic→None dejaba accent + márgenes extendidos pegados y
        // Acrylic→Blur custom arrancaba el motor GPU encima del acrylic.
        private enum AppliedMaterial { None, Blur, Acrylic }
        private AppliedMaterial _appliedMaterial = AppliedMaterial.None;

        // Blur nativo de DWM en Win11: se aplica al entrar en BackdropType.Blur
        // y se mantiene siempre (no solo al arrastrar). DWM compone el blur del
        // escritorio real a la cadencia del monitor, sin captura ni repintado
        // custom, así que no hay transición entre material nativo y GPU.
        private volatile bool _nativeBlurActive;

        // Opt-out por diagnóstico: FWF_HYBRID_NATIVE=0 vuelve al blur custom
        // (Win10 o fallback si el material nativo no está disponible).
        private static readonly bool _nativeBlurEnabled =
            Environment.GetEnvironmentVariable("FWF_HYBRID_NATIVE") != "0";

        /// <summary>
        /// Arrastre/redimensionado iniciado (WM_ENTERSIZEMOVE): marca el bucle
        /// modal. Con el blur nativo de Win11 no hay cadencia que ajustar; en
        /// el camino custom (Win10 o fallback) se sigue el refresco del monitor.
        /// </summary>
        private void OnMoveBegin()
        {
            _inMoveLoop = true;

            if (_nativeBlurActive ||
                _backdropType != FormBackdropType.Blur ||
                _d2dBlurHelper == null)
            {
                _moveWatchdogTimer?.Stop();
                return;
            }

            _moveWatchdogActive = true;
            _moveWatchdogArmed = false;

            // Sin límite extra al mover: la cadencia vuelve a ser la del monitor
            // (8 ms a 120 Hz). El límite real lo pone el repintado del form.
            ApplyBackdropRefreshMode();
            _moveWatchdogTimer?.Stop();
        }

        /// <summary>
        /// Arrastre finalizado (WM_EXITSIZEMOVE): en el camino custom reaplica
        /// la cadencia del monitor y programa un repaso a los 350 ms. Con el
        /// blur nativo de Win11 no hay cadencia que restaurar.
        /// </summary>
        private void OnMoveEnd()
        {
            _inMoveLoop = false;
            _moveWatchdogActive = false;
            _moveWatchdogArmed = false;

            if (_nativeBlurActive ||
                _backdropType != FormBackdropType.Blur ||
                _d2dBlurHelper == null)
            {
                _moveWatchdogTimer?.Stop();
                return;
            }

            ApplyBackdropRefreshMode();
            EnsureMoveWatchdogTimer();
            _moveWatchdogTimer!.Start();
        }

        /// <summary>
        /// Cambió la resolución o el refresco de un monitor (WM_DISPLAYCHANGE).
        /// El blur nativo de Win11 lo compone DWM; solo el camino custom debe
        /// recalcular su cadencia.
        /// </summary>
        private void OnDisplayChange()
        {
            if (_nativeBlurActive || _backdropType != FormBackdropType.Blur) return;
            ApplyBackdropRefreshMode();
        }

        /// <summary>
        /// Respaldo por si WM_ENTERSIZEMOVE se perdió: mensajes del bucle modal
        /// de arrastre sin watchdog activo lo activan igual (el timer cierra el
        /// estado a los 350 ms sin actividad de arrastre).
        /// </summary>
        private void OnMoveActivity()
        {
            _inMoveLoop = true;

            if (_nativeBlurActive ||
                _backdropType != FormBackdropType.Blur ||
                _d2dBlurHelper == null)
                return;

            // El blur custom sigue activo durante el arrastre: si el form cruza
            // a otro monitor, la cadencia debe seguirlo sin esperar a soltar.
            _d2dBlurHelper.ResetIdleCapture();

            IntPtr hwnd = _targetForm != null && !_targetForm.IsDisposed && _targetForm.IsHandleCreated
                ? _targetForm.Handle
                : IntPtr.Zero;
            string? deviceName = GetMonitorDeviceName(hwnd);
            if (!string.Equals(deviceName, _lastMonitorDevice, StringComparison.OrdinalIgnoreCase))
                ApplyBackdropRefreshMode();

            if (!_moveWatchdogActive)
            {
                _moveWatchdogActive = true;
                _moveWatchdogArmed = true;
                ApplyBackdropRefreshMode();
            }

            // Re-armar el watchdog en CADA mensaje del bucle (solo en modo
            // watchdog): el timer solo dispara cuando el arrastre se detiene
            // de verdad, aunque WM_EXITSIZEMOVE se haya perdido.
            if (_moveWatchdogArmed)
            {
                EnsureMoveWatchdogTimer();
                _moveWatchdogTimer!.Stop();
                _moveWatchdogTimer.Start();
            }
        }

        private void EnsureMoveWatchdogTimer()
        {
            if (_moveWatchdogTimer != null) return;
            _moveWatchdogTimer = new System.Windows.Forms.Timer { Interval = 350 };
            _moveWatchdogTimer.Tick += OnMoveWatchdogElapsed;
        }

        private void OnMoveWatchdogElapsed(object? sender, EventArgs e)
        {
            // Tick obsoleto encolado justo antes de un nuevo ENTER: el arrastre
            // sigue vivo, no cerrar el estado (OnMoveEnd volverá a programar el timer).
            if (_moveWatchdogActive && !_moveWatchdogArmed) return;

            bool wasWatchdog = _moveWatchdogArmed;
            _moveWatchdogTimer?.Stop();
            _moveWatchdogActive = false;
            _moveWatchdogArmed = false;
            // Watchdog disparado = el arrastre terminó sin WM_EXITSIZEMOVE:
            // el bucle modal ya no está activo.
            if (wasWatchdog) _inMoveLoop = false;
            ApplyBackdropRefreshMode();
        }

        /// <summary>
        /// Aplica la cadencia del backdrop al refresco del monitor (vsync).
        /// </summary>
        private void ApplyBackdropRefreshMode()
        {
            if (_nativeBlurActive || _d2dBlurHelper == null) return;

            IntPtr hwnd = _targetForm != null && !_targetForm.IsDisposed && _targetForm.IsHandleCreated
                ? _targetForm.Handle
                : IntPtr.Zero;
            string? deviceName = GetMonitorDeviceName(hwnd);
            _lastMonitorDevice = deviceName;

            int hz = GetDisplayRefreshRate(deviceName);
            int interval = Math.Max(1, (int)Math.Round(1000.0 / hz));
            _d2dBlurHelper.BackdropIntervalMs = interval;
            // Un arrastre/resize/DPI no debe esperar el intervalo de reposo.
            _d2dBlurHelper.ResetIdleCapture();

            if (Environment.GetEnvironmentVariable("FWF_DUMP_BACKDROP") == "1")
            {
                try
                {
                    System.IO.File.AppendAllText(
                        System.IO.Path.Combine(System.IO.Path.GetTempPath(), "fwf-backdrop-log.txt"),
                        $"  modo normal: {hz} Hz -> intervalo backdrop={interval}ms{Environment.NewLine}");
                }
                catch { }
            }
        }

        /// <summary>
        /// Traza del blur nativo solo con FWF_DUMP_BACKDROP=1.
        /// </summary>
        private static void LogNativeBlur(string message)
        {
            if (Environment.GetEnvironmentVariable("FWF_DUMP_BACKDROP") != "1") return;
            try
            {
                System.IO.File.AppendAllText(
                    System.IO.Path.Combine(System.IO.Path.GetTempPath(), "fwf-backdrop-log.txt"),
                    $"{DateTime.Now:HH:mm:ss.fff} blur nativo: {message}{Environment.NewLine}");
            }
            catch { }
        }

        /// <summary>Descarta el frame pendiente del coalescer y libera su slot.</summary>
        private void DropPendingBlurFrame()
        {
            Volatile.Write(ref _blurApplyScheduled, 0);
            BlurFrame? pending = Interlocked.Exchange(ref _pendingBlurFrame, null);
            if (pending != null)
                _d2dBlurHelper?.ReleaseBackdropBuffer(pending.Pixels);
        }

        // 🔥 INYECCIÓN: Lógica de energía (Aceleración GPU)
        private void TargetForm_Activated(object? sender, EventArgs e)
        {
            if (_d2dBlurHelper != null) _d2dBlurHelper.CurrentState = BlurRenderState.HighPerformance;
        }

        private void TargetForm_Deactivate(object? sender, EventArgs e)
        {
            if (_d2dBlurHelper != null) _d2dBlurHelper.CurrentState = BlurRenderState.PowerSaving;
        }

        private void TargetForm_HandleCreated(object? sender, EventArgs e)
        {
            if (_targetForm == null || _targetForm.IsDisposed) return;
            // El HWND del overlay muere con el del owner y su superficie
            // layered se pierde: invalidar fuerza a reconstruir y reempujar el
            // borde en el siguiente paint (también si el form estaba oculto).
            InvalidateCachedBorder();
            ApplyModernEffects();
            _targetForm.Invalidate();
        }

        private void TargetForm_Paint_Hybrid(object? sender, PaintEventArgs e)
        {
            if (_targetForm == null) return;

            // En el diseñador no hay overlay ni motor Skia: se dibuja una guía
            // GDI+ con el radio configurado para que el valor se vea mientras
            // se edita la propiedad. En runtime sigue mandando Skia.
            if (DesignMode)
            {
                PaintDesignerBorderPreview(e.Graphics);
                return;
            }

            bool isWin11 = WindowsVersionHelper.IsWindows11OrGreater();

            // ¿Hay algo real que dibujar? El borde si hay grosor; el trazo de
            // suavizado solo en None y Acrylic pre-Win11. En Blur manda DWM y
            // en Acrylic Win11 también.
            bool needsBorder = _borderThickness > 0;
            bool needsRoundingStroke = _borderRadius > 0 &&
                (_backdropType == FormBackdropType.None ||
                 (_backdropType == FormBackdropType.Acrylic && !isWin11));

            if (!needsBorder && !needsRoundingStroke)
            {
                // Sin borde que pintar hay que vaciar el overlay: su superficie
                // conserva el último bitmap compuesto. Sin esto, quitar el
                // grosor dejaba el borde anterior pegado hasta el próximo
                // rebuild (BorderRadius = 0 ya no implica "sin borde").
                ClearPushedBorder();
                return;
            }

            // Borde SOLO Skia. Sin fallback GDI: un fallo se registra y el
            // borde se omite en ese frame (se reintenta en el próximo).
            try { PaintSkiaSmoothing(e.Graphics); }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"PaintSkiaSmoothing failed: {ex.Message}");
            }
        }

        /// <summary>
        /// Guía de tiempo de diseño: contorno redondeado con el radio y el
        /// grosor configurados. Con grosor 0 se muestra punteado para no
        /// confundirlo con un borde real. No se usa en runtime.
        /// </summary>
        private void PaintDesignerBorderPreview(Graphics g)
        {
            Form? form = _targetForm;
            if (form == null) return;

            int w = form.Width;
            int h = form.Height;
            if (w <= 2 || h <= 2) return;

            float thick = _borderThickness > 0 ? _borderThickness : 1.5f;
            Color color = _borderThickness > 0 ? _borderColor : Color.DarkGray;
            // El borde real suele ser semitransparente; para la guía se sube
            // el alfa lo justo para que se vea sobre cualquier fondo.
            if (color.A < 160) color = Color.FromArgb(160, color.R, color.G, color.B);

            float scale = GetScaleFactor();
            if (scale <= 0f) scale = 1f;
            int radius = GetEffectiveBorderRadius(w, h);
            float drawRadius = radius * scale;

            float inset = thick / 2f;
            var rect = new RectangleF(inset, inset, w - thick - 1f, h - thick - 1f);

            GraphicsState state = g.Save();
            try
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using (GraphicsPath path = CreateRoundedPath(rect, drawRadius))
                using (var pen = new Pen(color, thick)
                {
                    DashStyle = _borderThickness > 0 ? DashStyle.Solid : DashStyle.Dash
                })
                {
                    g.DrawPath(pen, path);
                }
            }
            finally
            {
                g.Restore(state);
            }
        }

        private static GraphicsPath CreateRoundedPath(RectangleF rect, float radius)
        {
            var path = new GraphicsPath();
            float d = radius * 2f;
            if (d <= 0f)
            {
                // Radio 0 también es información: rectángulo recto.
                path.AddRectangle(rect);
                return path;
            }

            path.AddArc(rect.X, rect.Y, d, d, 180f, 90f);
            path.AddArc(rect.Right - d, rect.Y, d, d, 270f, 90f);
            path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0f, 90f);
            path.AddArc(rect.X, rect.Bottom - d, d, d, 90f, 90f);
            path.CloseFigure();
            return path;
        }

        private SKBitmap? _skBorderBitmap;
        private Bitmap? _borderPresentationBitmap;
        private SKPaint? _skSharedPaint;

        private int _lastWidth, _lastHeight, _lastRadius;
        private Color _lastColor;
        private float _lastThickness;
        private float _lastScale;
        private FormBackdropType _lastBackdrop;
        private int _lastBackColorArgb;
        private bool _overlayBitmapPushed;

        /// <summary>
        /// Escala física/lógica del form. `DeviceDpi` ya la conoce WinForms y
        /// evita crear un HDC/Graphics en cada paint y en cada Resize.
        /// </summary>
        private float GetScaleFactor()
        {
            Form? form = _targetForm;
            if (form == null || form.IsDisposed) return 1f;
            try
            {
                int dpi = form.DeviceDpi;
                if (dpi > 0) return dpi / 96f;
            }
            catch { }

            try
            {
                using (Graphics g = form.CreateGraphics())
                {
                    return g.DpiX / 96f;
                }
            }
            catch { return 1f; }
        }

        private void PaintSkiaSmoothing(Graphics g)
        {
            if (_targetForm == null) return;
            int w = _targetForm.Width;
            int h = _targetForm.Height;
            if (w <= 0 || h <= 0) return;
            float scale = GetScaleFactor();
            int logicalRadius = GetEffectiveBorderRadius(w, h);
            float actualThickness = _borderThickness > 0 ? _borderThickness : 0f;
            Color actualColor = _borderThickness > 0 ? _borderColor : Color.Transparent;

            int scaledRadius = (int)Math.Round((double)(logicalRadius * scale));
            // El bitmap de presentación GDI solo existe sin overlay: exigirlo
            // en la clave reconstruía el borde en cada paint con overlay vivo.
            bool needsPresentation = DesignMode || _overlayWindow == null || _overlayWindow.IsDisposed;
            bool rebuilt = false;
            if (_skBorderBitmap == null || (needsPresentation && _borderPresentationBitmap == null) ||
                _lastWidth != w || _lastHeight != h ||
                _lastRadius != logicalRadius || _lastColor != actualColor || Math.Abs(_lastThickness - actualThickness) > 0.01f ||
                Math.Abs(_lastScale - scale) > 0.001f ||
                _lastBackdrop != _backdropType || _lastBackColorArgb != _targetForm.BackColor.ToArgb())
            {
                rebuilt = true;
                _overlayBitmapPushed = false;
                // El overlay no debe seguir leyendo un SKBitmap que se libera,
                // pero ocultarlo en cada frame de resize provoca churn de
                // ShowWindow: soltar la referencia sin ocultar es suficiente.
                if (_overlayWindow is { IsDisposed: false })
                    _overlayWindow.DetachSkiaBitmapForOverlay();
                SafeDispose(ref _borderPresentationBitmap);
                SafeDispose(ref _skBorderBitmap);

                _skBorderBitmap = new SKBitmap(w, h, SKColorType.Bgra8888, SKAlphaType.Premul);
                using (var canvas = new SKCanvas(_skBorderBitmap))
                {
                    canvas.Clear(SKColors.Transparent);
                    if (_skSharedPaint == null)
                    {
                        _skSharedPaint = new SKPaint
                        {
                            IsAntialias = true,
                            Style = SKPaintStyle.Stroke,
                            StrokeJoin = SKStrokeJoin.Round,
                            StrokeCap = SKStrokeCap.Round
                        };
                    }

                    if (_backdropType == FormBackdropType.None && scaledRadius > 0)
                    {
                        float strokeW = 4f * scale;
                        float strokeInset = strokeW / 2f;

                        using var hidePaint = new SKPaint
                        {
                            Color = _targetForm.BackColor.ToSKColor(),
                            IsAntialias = true,
                            Style = SKPaintStyle.Stroke,
                            StrokeWidth = strokeW
                        };
                        SKRect hideRect = new SKRect(strokeInset, strokeInset, w - strokeInset, h - strokeInset);
                        float hideRad = Math.Max(0, scaledRadius - strokeInset);
                        canvas.DrawRoundRect(hideRect, hideRad, hideRad, hidePaint);
                    }
                    else if (_backdropType == FormBackdropType.Acrylic && scaledRadius > 0 && !WindowsVersionHelper.IsWindows11OrGreater())
                    {
                        float strokeW = 2f * scale;
                        float strokeInset = strokeW / 2f;
                        using var smoothPaint = new SKPaint
                        {
                            IsAntialias = true,
                            Style = SKPaintStyle.Stroke,
                            Color = Color.FromArgb(40, 255, 255, 255).ToSKColor(),
                            StrokeWidth = strokeW
                        };
                        SKRect smoothRect = new SKRect(strokeInset, strokeInset, w - strokeInset, h - strokeInset);
                        float smoothRad = Math.Max(0, scaledRadius - strokeInset);
                        canvas.DrawRoundRect(smoothRect, smoothRad, smoothRad, smoothPaint);
                    }

                    if (actualThickness > 0)
                    {
                        float strokeW = actualThickness * scale;
                        float strokeInset = strokeW / 2f;

                        _skSharedPaint.Color = actualColor.ToSKColor();
                        _skSharedPaint.StrokeWidth = strokeW;
                        SKRect drawRect = new SKRect(strokeInset, strokeInset, w - strokeInset, h - strokeInset);
                        float rad = Math.Max(0, scaledRadius - strokeInset);
                        canvas.DrawRoundRect(drawRect, rad, rad, _skSharedPaint);
                    }
                }

                if (needsPresentation)
                {
                    _borderPresentationBitmap = new Bitmap(w, h, _skBorderBitmap.RowBytes, System.Drawing.Imaging.PixelFormat.Format32bppPArgb, _skBorderBitmap.GetPixels());
                }

                _lastWidth = w;
                _lastHeight = h; _lastRadius = logicalRadius;
                _lastColor = actualColor; _lastThickness = actualThickness;
                _lastScale = scale;
                _lastBackdrop = _backdropType;
                _lastBackColorArgb = _targetForm.BackColor.ToArgb();
            }

            if (!DesignMode && _overlayWindow != null && !_overlayWindow.IsDisposed)
            {
                // El overlay es una ventana propia: el bitmap ya empujado sigue
                // visible hasta que cambie. Reenviarlo en cada paint costaba
                // ~16 ms de UpdateLayeredWindow sin aportar nada.
                if (rebuilt || !_overlayBitmapPushed)
                {
                    _overlayWindow.SetSkiaBitmapForOverlay(_skBorderBitmap);
                    _overlayBitmapPushed = true;
                }
            }
            else if (_borderPresentationBitmap != null)
            {
                var oldComposite = g.CompositingMode;                g.CompositingMode = System.Drawing.Drawing2D.CompositingMode.SourceCopy;
                g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
                g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                g.DrawImageUnscaled(_borderPresentationBitmap, 0, 0);
                g.CompositingMode = oldComposite;
            }
        }

        private void UpdateFormBackground()
        {
            if (_targetForm == null || DesignMode || !_targetForm.IsHandleCreated) return;

            // Primera aplicación con handle: el diseñador ya terminó y este es
            // el fondo real del form (p. ej. Teal), no el color por defecto que
            // había cuando se asignó TargetForm.
            if (!_hasOriginalBackground)
            {
                _originalBackColor = _targetForm.BackColor;
                _originalTransparencyKey = _targetForm.TransparencyKey;
                _hasOriginalBackground = true;
            }

            // Negro solo cuando el backdrop lo necesita de verdad:
            // - Blur compone sobre negro (siempre).
            // - Acrylic en Win11 usa el base negro salvo opt-out explícito.
            bool wantsBlack = _backdropType == FormBackdropType.Blur ||
                              (_backdropType == FormBackdropType.Acrylic &&
                               WindowsVersionHelper.IsWindows11OrGreater() &&
                               _autoSetBlackBackground);

            if (wantsBlack)
            {
                _targetForm.TransparencyKey = Color.Empty;
                _targetForm.BackColor = Color.Black;
            }
            else
            {
                // None/Acrylic sin base negra: devolver el fondo de diseño.
                RestoreOriginalFormBackground();
            }

            ApplyTitleBarTheme();
        }

        /// <summary>
        /// Title bar automático: oscuro cuando el fondo efectivo del form es
        /// oscuro (p. ej. el negro de Blur) y claro en caso contrario.
        /// </summary>
        private void ApplyTitleBarTheme()
        {
            Form? form = _targetForm;
            if (form == null || form.IsDisposed || DesignMode || !form.IsHandleCreated) return;

            try
            {
                int dark = form.BackColor.GetBrightness() < 0.5f ? 1 : 0;
                NativeMethods.DwmSetWindowAttribute(
                    form.Handle, NativeMethods.DWMWA_USE_IMMERSIVE_DARK_MODE,
                    ref dark, Marshal.SizeOf(typeof(int)));
            }
            catch { }
        }

        private void TargetForm_BackColorChanged(object? sender, EventArgs e)
        {
            ApplyTitleBarTheme();
        }

        private void RestoreOriginalFormBackground()
        {
            if (_targetForm == null || !_hasOriginalBackground || DesignMode) return;
            try
            {
                _targetForm.TransparencyKey = _originalTransparencyKey;
                _targetForm.BackColor = _originalBackColor;
            }
            catch { }
        }

        private void TargetForm_ResizeBegin(object? sender, EventArgs e)
        {
            if (_targetForm != null && EnableDrag && DragOpacity < 1.0)
            {
                _originalOpacity = _targetForm.Opacity;
                _targetForm.Opacity = DragOpacity;
            }
        }

        private void TargetForm_Resize(object? sender, EventArgs e)
        {
            if (_targetForm != null)
            {
                // Un resize con el form oculto no genera paint: descartar la
                // superficie para no mostrar el tamaño anterior al reaparecer.
                if (!_targetForm.Visible) InvalidateCachedBorder();

                // 🔥 INYECCIÓN: Suspender el BlurGPU si la ventana se minimiza
                if (_d2dBlurHelper != null)
                {
                    if (_targetForm.WindowState == FormWindowState.Minimized)
                        _d2dBlurHelper.CurrentState = BlurRenderState.Idle;
                    else
                        _d2dBlurHelper.CurrentState = _targetForm.Focused ? BlurRenderState.HighPerformance : BlurRenderState.PowerSaving;

                    // Con el bucle modal de arrastre activo, el loop ya sigue el
                    // refresco del monitor; forzar aquí saltaría la cadencia y
                    // saturaría la UI durante el resize interactivo.
                    if (!_inMoveLoop)
                        _d2dBlurHelper.RequestRender();
                }
            }
            ApplyCustomRegion();
        }
        /// <summary>
        /// Radio lógico que cabe de verdad en la ventana. Se calcula al vuelo
        /// y nunca modifica `_borderRadius`, así que achicar la ventana no
        /// destruye el valor configurado en el diseñador.
        /// </summary>
        private int GetEffectiveBorderRadius(int width, int height)
        {
            // Width/Height llegan en píxeles físicos y `_borderRadius` es
            // lógico: el límite hay que calcularlo en unidades lógicas o a
            // 150 % el radio se saldría del área.
            float scale = GetScaleFactor();
            if (scale <= 0f) scale = 1f;
            int maxLogical = (int)(Math.Min(Math.Max(1, width), Math.Max(1, height)) / scale / 2f) - 2;
            return Math.Min(Math.Max(0, _borderRadius), Math.Max(0, maxLogical));
        }

        /// <summary>
        /// Preferencia de esquinas de DWM en Win11. En Blur/Acrylic no hay
        /// región GDI y manda DWM; en None la región ya dibuja el radio, así
        /// que DWM queda recto para no redondear dos veces. BorderRadius = 0
        /// siempre pide esquinas rectas.
        /// </summary>
        private void ApplyDwmCornerPreference()
        {
            Form? form = _targetForm;
            if (form == null || DesignMode || !form.IsHandleCreated ||
                !WindowsVersionHelper.IsWindows11OrGreater())
                return;

            try
            {
                int radius = GetEffectiveBorderRadius(form.Width, form.Height);
                int cornerPref = (radius > 0 && _backdropType != FormBackdropType.None)
                    ? NativeMethods.DWMWCP_ROUND
                    : NativeMethods.DWMWCP_DONOTROUND;
                NativeMethods.DwmSetWindowAttribute(
                    form.Handle, NativeMethods.DWMWA_WINDOW_CORNER_PREFERENCE,
                    ref cornerPref, Marshal.SizeOf(typeof(int)));
            }
            catch { }
        }

        private void ApplyCustomRegion()
        {
            if (_targetForm == null || DesignMode) return;

            ApplyDwmCornerPreference();

            // 🔥 CORRECCIÓN CLAVE: Blur ahora se incluye para limpiar su Región en Win11 = Esquinas Perfectas.
            if ((_backdropType == FormBackdropType.Acrylic || _backdropType == FormBackdropType.Blur) && WindowsVersionHelper.IsWindows11OrGreater())
            {
                _targetForm.Region = null;
                return;
            }

            int radius = GetEffectiveBorderRadius(_targetForm.Width, _targetForm.Height);
            if (radius > 0)
            {
                try
                {
                    float scale = GetScaleFactor();
                    int physRadius = (int)Math.Round((double)(radius * scale));

                    int inset = (_backdropType == FormBackdropType.None) ? 2 : 0;
                    int gdiRadius = Math.Max(1, physRadius - inset);
                    int diameter = gdiRadius * 2;
                    IntPtr ptr = IntPtr.Zero;
                    Region? region = null;
                    try
                    {
                        ptr = NativeMethods.CreateRoundRectRgn(inset, inset, _targetForm.Width - inset + 1, _targetForm.Height - inset + 1, diameter, diameter);
                        region = Region.FromHrgn(ptr);
                        _targetForm.Region = region;
                        // La región pasa a ser propiedad del control: no
                        // liberarla aquí.
                        region = null;
                    }
                    finally
                    {
                        // Si algo lanza, ni el HRGN ni la Region recién creada
                        // deben perderse. Si el setter ya la guardó (p. ej. el
                        // throw vino de RegionChanged), es propiedad del control:
                        // disponerla dejaría form.Region en un objeto muerto.
                        if (ptr != IntPtr.Zero) NativeMethods.DeleteObject(ptr);
                        if (region != null)
                        {
                            bool stored = false;
                            try { stored = ReferenceEquals(_targetForm.Region, region); }
                            catch { }
                            if (!stored) region.Dispose();
                        }
                    }
                }
                catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"ApplyCustomRegion: {ex.Message}"); }
            }
            else
            {
                _targetForm.Region = null;
            }
        }

        private void AutoDrag_MouseDown(object? sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left && _targetForm != null && EnableDrag)
            {
                NativeMethods.ReleaseCapture();
                NativeMethods.SendMessage(_targetForm.Handle, NativeMethods.WM_NCLBUTTONDOWN, NativeMethods.HT_CAPTION, 0);
            }
        }

        // Acrylic del BackdropType.Acrylic: blanco 40, igual que el tinte del
        // blur custom. El blur nativo de Blur usa SetAccentState(..., 0) para
        // que el resultado salga sin tinte.
        private void EnableAcrylic()
        {
            if (!SetAccentState(NativeMethods.ACCENT_ENABLE_ACRYLICBLURBEHIND, 0x40FFFFFF))
                System.Diagnostics.Debug.WriteLine("EnableAcrylic: no se pudo aplicar el accent policy");
        }

        /// <summary>
        /// Material nativo del BackdropType.Blur en Win11: blur puro de DWM
        /// (ACCENT_ENABLE_BLURBEHIND, sin Acrylic: sin tinte ni grano) + marco
        /// extendido para que el vidrio cubra todo el cliente. Se mantiene
        /// siempre activo; DWM lo compone a la cadencia del monitor.
        /// Devuelve false si el material no queda realmente aplicado.
        /// </summary>
        private bool EnableNativeBlur()
        {
            if (_targetForm == null || DesignMode || !_targetForm.IsHandleCreated) return false;
            try
            {
                // Sin material de sistema: el blur lo aporta el accent policy.
                // DWMWA_SYSTEMBACKDROP_TYPE no existe antes de 22H2; su HRESULT
                // no es crítico y por eso no se comprueba.
                int backdropValue = 1; // DWMSBT_NONE
                NativeMethods.DwmSetWindowAttribute(_targetForm.Handle, NativeMethods.DWMWA_SYSTEMBACKDROP_TYPE, ref backdropValue, Marshal.SizeOf(typeof(int)));

                var margins = new NativeMethods.MARGINS { cxLeftWidth = -1, cxRightWidth = -1, cyTopHeight = -1, cyBottomHeight = -1 };
                int marginsHr = NativeMethods.DwmExtendFrameIntoClientArea(_targetForm.Handle, ref margins);
                if (marginsHr < 0)
                {
                    System.Diagnostics.Debug.WriteLine($"EnableNativeBlur: DwmExtendFrameIntoClientArea hr=0x{marginsHr:X8}");
                    return false;
                }

                // Blur clásico: gaussiano puro, sin el tinte/grano del Acrylic.
                // GradientColor en 0 para no teñir el resultado. Si el accent
                // no se aplica, el cliente se quedaría negro: fallback custom.
                if (!SetAccentState(NativeMethods.ACCENT_ENABLE_BLURBEHIND, 0))
                {
                    System.Diagnostics.Debug.WriteLine("EnableNativeBlur: SetWindowCompositionAttribute devolvió 0");
                    return false;
                }

                // Preferencia cosmética: la aplica ApplyCustomRegion() al
                // entrar en el camino nativo.
                return true;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"EnableNativeBlur: {ex.Message}");
                return false;
            }
        }

        /// <summary>
        /// Retira el material nativo de DWM (Blur o Acrylic): accent policy,
        /// márgenes extendidos y SYSTEMBACKDROP_TYPE. La imagen de fondo del
        /// usuario se conserva en `_savedBackgroundImage`: se devuelve al
        /// salir de Blur (nativo o custom) o se descarta si el usuario puso
        /// otra.
        /// </summary>
        private void DisableNativeBlur()
        {
            _nativeBlurActive = false;
            _appliedMaterial = AppliedMaterial.None;

            Form? form = _targetForm;
            if (form == null || DesignMode) return;

            try
            {
                if (form.IsHandleCreated)
                {
                    _ = SetAccentState(NativeMethods.ACCENT_DISABLED, 0);

                    var margins = default(NativeMethods.MARGINS);
                    NativeMethods.DwmExtendFrameIntoClientArea(form.Handle, ref margins);

                    int noneVal = 1; // DWMSBT_NONE
                    NativeMethods.DwmSetWindowAttribute(form.Handle, NativeMethods.DWMWA_SYSTEMBACKDROP_TYPE, ref noneVal, Marshal.SizeOf(typeof(int)));
                }
            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"DisableNativeBlur: {ex.Message}"); }
        }

        /// <summary>
        /// Guarda la imagen/layout de fondo del usuario antes de que Blur los
        /// sustituya. No guarda el frame custom y actualiza la referencia si
        /// el usuario cambia la imagen mientras el backdrop está activo.
        /// </summary>
        private void CaptureUserBackgroundImage()
        {
            Form? form = _targetForm;
            if (form == null || form.IsDisposed) return;

            Image? current = form.BackgroundImage;
            if (_blurBackdropBitmap != null && ReferenceEquals(current, _blurBackdropBitmap)) return;

            // Una imagen real del usuario reemplaza la guardada y trae su
            // layout: si la cambió a mitad de sesión, se respeta al salir.
            // `null` puede ser el estado que dejó el propio Blur.
            if (current != null)
            {
                if (!ReferenceEquals(current, _savedBackgroundImage))
                {
                    _savedBackgroundImage = current;
                    _savedBackgroundImageLayout = form.BackgroundImageLayout;
                    _savedBackgroundImageLayoutSet = true;
                }
                else if (!_savedBackgroundImageLayoutSet)
                {
                    _savedBackgroundImageLayout = form.BackgroundImageLayout;
                    _savedBackgroundImageLayoutSet = true;
                }
            }
            else if (!_savedBackgroundImageLayoutSet)
            {
                // Primera captura sin imagen: guardar el layout para devolverlo
                // si el camino custom lo fuerza a Stretch.
                _savedBackgroundImageLayout = form.BackgroundImageLayout;
                _savedBackgroundImageLayoutSet = true;
            }
        }

        /// <summary>
        /// Devuelve la imagen del usuario y su layout al salir de Blur solo si
        /// la retiramos nosotros (no hay imagen o sigue el frame custom). Si el
        /// usuario puso otra mientras tanto, se respeta.
        /// </summary>
        private void RestoreUserBackgroundImage()
        {
            Image? saved = _savedBackgroundImage;
            ImageLayout savedLayout = _savedBackgroundImageLayout;
            bool hasLayout = _savedBackgroundImageLayoutSet;
            _savedBackgroundImage = null;
            _savedBackgroundImageLayoutSet = false;

            Form? form = _targetForm;
            if (form == null || form.IsDisposed) return;

            Image? current = form.BackgroundImage;
            if (current == null || ReferenceEquals(current, _blurBackdropBitmap))
            {
                try { form.BackgroundImage = saved; } catch { }
                if (hasLayout)
                {
                    try { form.BackgroundImageLayout = savedLayout; } catch { }
                }
            }
        }

        /// <summary>
        /// Aplica un accent policy al HWND. Devuelve false si Windows rechaza
        /// el material, para que el llamador pueda usar el blur custom.
        /// </summary>
        private bool SetAccentState(int state, int gradientColor = 0x40FFFFFF)
        {
            if (_targetForm == null || DesignMode || !_targetForm.IsHandleCreated) return false;

            var accent = new NativeMethods.AccentPolicy
            {
                AccentState = state,
                AccentFlags = 0,
                GradientColor = gradientColor,
                AnimationId = 0
            };

            var accentStructSize = Marshal.SizeOf(typeof(NativeMethods.AccentPolicy));
            IntPtr accentPtr = IntPtr.Zero;
            try
            {
                accentPtr = Marshal.AllocHGlobal(accentStructSize);
                Marshal.StructureToPtr(accent, accentPtr, false);
                var data = new NativeMethods.WindowCompositionAttributeData
                {
                    Attribute = NativeMethods.WindowCompositionAttribute.WCA_ACCENT_POLICY,
                    SizeOfData = accentStructSize,
                    Data = accentPtr
                };
                return NativeMethods.SetWindowCompositionAttribute(_targetForm.Handle, ref data) != 0;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"SetAccentState: {ex.Message}");
                return false;
            }
            finally
            {
                if (accentPtr != IntPtr.Zero) Marshal.FreeHGlobal(accentPtr);
            }
        }

        /// <summary>
        /// Permite probar Blur/Acrylic y el overlay sin editar el diseñador:
        ///   FWF_BACKDROP=Blur|Acrylic|None
        ///   FWF_BORDER_THICKNESS=2
        /// Solo diagnóstico: sin variables activas no cambia nada.
        /// </summary>
        private void ApplyDiagnosticOverrides()
        {
            try
            {
                string? backdrop = Environment.GetEnvironmentVariable("FWF_BACKDROP");
                if (!string.IsNullOrWhiteSpace(backdrop) &&
                    Enum.TryParse(backdrop, true, out FormBackdropType parsedBackdrop))
                {
                    _backdropType = parsedBackdrop;
                }

                string? thickness = Environment.GetEnvironmentVariable("FWF_BORDER_THICKNESS");
                if (!string.IsNullOrWhiteSpace(thickness) &&
                    float.TryParse(thickness, System.Globalization.NumberStyles.Float,
                                   System.Globalization.CultureInfo.InvariantCulture, out float parsedThickness))
                {
                    _borderThickness = parsedThickness;
                }

                // Simula un cambio de DPI a los 2.5 s para poder verificar la
                // invalidación de cachés sin cambiar la escala de Windows.
                if (!_fakeDpiScheduled &&
                    int.TryParse(Environment.GetEnvironmentVariable("FWF_FAKE_DPI"), out int fakeDpi) &&
                    fakeDpi >= 96)
                {
                    _fakeDpiScheduled = true;
                    var timer = new System.Windows.Forms.Timer { Interval = 2500 };
                    _fakeDpiTimer = timer;
                    timer.Tick += (s, e) =>
                    {
                        timer.Stop();
                        timer.Dispose();
                        if (ReferenceEquals(_fakeDpiTimer, timer)) _fakeDpiTimer = null;
                        if (_disposed) return;
                        HandleDpiChange(_targetForm?.DeviceDpi ?? 96, fakeDpi);
                    };
                    timer.Start();
                }
            }
            catch { }
        }

        public void ApplyModernEffects()
        {
            if (_disposed || _targetForm == null || !_targetForm.IsHandleCreated || DesignMode) return;
            ApplyDiagnosticOverrides();
            bool isWin11 = WindowsVersionHelper.IsWindows11OrGreater();
            bool isWin10 = WindowsVersionHelper.IsWindows10OrGreater();

            // Retirar el material nativo que ya no corresponde al backdrop
            // actual: accent policy, márgenes extendidos y SYSTEMBACKDROP_TYPE.
            // Antes solo se limpiaba el Blur nativo, así que Acrylic→None dejaba
            // el tinte pegado y Acrylic→Blur custom montaba el motor GPU encima
            // del material de DWM.
            AppliedMaterial wantedMaterial = _backdropType == FormBackdropType.Blur
                ? AppliedMaterial.Blur
                : _backdropType == FormBackdropType.Acrylic
                    ? AppliedMaterial.Acrylic
                    : AppliedMaterial.None;

            if (_appliedMaterial != AppliedMaterial.None && _appliedMaterial != wantedMaterial)
            {
                bool wasNativeBlur = _nativeBlurActive;
                DisableNativeBlur();
                if (wasNativeBlur)
                {
                    RestoreControlsTransparency();
                    RestoreUserBackgroundImage();
                }
            }

            _targetForm.Paint -= TargetForm_PaintDesktopAcrylic;
            if (_backdropType == FormBackdropType.None)
            {
                if (isWin11)
                {
                    try
                    {
                        int noneVal = 1;
                        NativeMethods.DwmSetWindowAttribute(_targetForm.Handle, NativeMethods.DWMWA_SYSTEMBACKDROP_TYPE, ref noneVal, Marshal.SizeOf(typeof(int)));
                    }
                    catch { }
                }
                lock (_backdropLock) { SafeDispose(ref _desktopAcrylicCache); }
                ApplyCustomRegion();
                UpdateFormBackground();
                return;
            }

            if (_backdropType == FormBackdropType.Acrylic)
            {
                if (isWin11)
                {
                    try
                    {
                        NativeMethods.MARGINS margins = new NativeMethods.MARGINS { cxLeftWidth = -1, cxRightWidth = -1, cyTopHeight = -1, cyBottomHeight = -1 };
                        NativeMethods.DwmExtendFrameIntoClientArea(_targetForm.Handle, ref margins);
                        EnableAcrylic();
                        int backdropValue = 3;
                        NativeMethods.DwmSetWindowAttribute(_targetForm.Handle, NativeMethods.DWMWA_SYSTEMBACKDROP_TYPE, ref backdropValue, Marshal.SizeOf(typeof(int)));
                        ApplyCustomRegion();
                        _appliedMaterial = AppliedMaterial.Acrylic;
                    }
                    catch { }
                }
                else if (isWin10)
                {
                    EnableAcrylic();
                    ApplyCustomRegion();
                    _appliedMaterial = AppliedMaterial.Acrylic;
                }
                else
                {
                    _targetForm.Paint += TargetForm_PaintDesktopAcrylic;
                    ApplyCustomRegion();
                    _ = CaptureDesktopBackgroundAsync();
                }
            }
            else if (_backdropType == FormBackdropType.Blur)
            {
                // Win11: blur nativo de DWM SIEMPRE (no solo al arrastrar).
                // Sin transición al custom, sin captura ni repintado por frame.
                bool useNative = isWin11 && _nativeBlurEnabled && EnableNativeBlur();

                if (useNative)
                {
                    _appliedMaterial = AppliedMaterial.Blur;
                    // Guardar cualquier imagen del usuario antes de retirarla.
                    // Si puso una nueva estando en nativo, pasa a ser la que se
                    // restaura al salir (solo si no la volvió a cambiar).
                    CaptureUserBackgroundImage();

                    if (!_nativeBlurActive)
                    {
                        _nativeBlurActive = true;
                        _moveWatchdogActive = false;
                        _moveWatchdogArmed = false;
                        _moveWatchdogTimer?.Stop();

                        _d2dBlurHelper?.Stop();
                        _d2dBlurHelper?.SetBackdropSink(null);
                        // Retirar el frame custom sin apagar el material nativo
                        // que se acaba de activar ni devolver la imagen todavía.
                        ClearBlurBackdrop(disableNative: false, restoreBackground: false);
                        // En nativo no debe quedar motor custom vivo (ni sus
                        // buffers GPU): se libera para no solapar ambos caminos.
                        SafeDispose(ref _d2dBlurHelper);
                        EnableDoubleBuffering(_targetForm);
                        LogNativeBlur("blur nativo ON (permanente)");
                    }

                    // El vidrio de DWM no admite una imagen encima.
                    if (_targetForm.BackgroundImage != null)
                        _targetForm.BackgroundImage = null;

                    ApplyCustomRegion();
                    _targetForm.Invalidate(true);
                }
                else
                {
                    // Win10 o fallback: blur custom con captura GPU.
                    if (_nativeBlurActive)
                    {
                        _nativeBlurActive = false;
                        DisableNativeBlur();
                    }
                    else if (isWin11)
                    {
                        // EnableNativeBlur pudo dejar atributos a medias si
                        // falló: limpiarlos antes de arrancar el camino custom.
                        DisableNativeBlur();
                    }

                    // Conservar la imagen del usuario durante toda la sesión
                    // de Blur: el frame custom la sustituye en BackgroundImage.
                    CaptureUserBackgroundImage();

                    if (isWin11)
                    {
                        try
                        {
                            int noneVal = 1;
                            NativeMethods.DwmSetWindowAttribute(_targetForm.Handle, NativeMethods.DWMWA_SYSTEMBACKDROP_TYPE, ref noneVal, Marshal.SizeOf(typeof(int)));
                        }
                        catch { }
                    }

                    ApplyCustomRegion(); // Llama a nuestra corrección para limpiar la región de GDI

                    if (_d2dBlurHelper == null)
                    {
                        _d2dBlurHelper = new Direct2DBlurHelper(_targetForm);
                    }
                    EnableDoubleBuffering(_targetForm);
                    AdaptNativeControlsToBackdrop(_targetForm, _targetForm.BackColor);

                    _d2dBlurHelper.SetBackdropSink(OnBlurBackdrop);
                    ApplyBackdropRefreshMode();
                    _d2dBlurHelper.SetSuspended(false);

                    // Diagnóstico: permite probar intensidades sin editar el diseñador.
                    if (int.TryParse(Environment.GetEnvironmentVariable("FWF_BLUR_AMOUNT"), out int dbgAmount) && dbgAmount > 0)
                    {
                        _d2dBlurHelper.BlurAmount = dbgAmount;
                    }

                    _d2dBlurHelper.Start();
                }
            }

            UpdateFormBackground();

            // Debe ir DESPUÉS de UpdateFormBackground: es quien fija el
            // BackColor negro del modo Blur. Si se hace antes, los FluentElement
            // se quedan con el color del diseñador (p. ej. Teal).
            // Los FluentElement tienen BackColor=Transparent, lo que hace que
            // WinForms repinte el form entero una vez por hijo. Como OnPaint ya
            // compone el fondo del padre en el buffer del hijo, ese repintado
            // era trabajo duplicado: 8 paints del form por frame. El blur
            // nativo sí necesita los controles transparentes para dejar ver
            // el vidrio de DWM.
            if (_backdropType == FormBackdropType.Blur)
            {
                if (_nativeBlurActive)
                {
                    // El vidrio nativo debe verse bajo los controles que
                    // heredaron el fondo de diseño y bajo los que ya eran
                    // negros (UpdateFormBackground acaba de fijar el negro).
                    if (_hasOriginalBackground)
                        AdaptNativeControlsToBackdrop(_targetForm, _originalBackColor);
                    AdaptNativeControlsToBackdrop(_targetForm, _targetForm.BackColor);
                }
                else
                {
                    MakeControlsOpaque(_targetForm, _targetForm.BackColor);
                }
            }
        }

        private void TargetForm_ResizeEnd(object? sender, EventArgs e)
        {
            if (_targetForm != null && EnableDrag && DragOpacity < 1.0)
                _targetForm.Opacity = _originalOpacity;
            if (_backdropType == FormBackdropType.Blur)
            {
                ApplyCustomRegion();

                // Refresco al soltar. RequestRender no bloquea el hilo UI
                // (ForceImmediateRender hacía BitBlt + blur bajo el lock).
                _d2dBlurHelper?.RequestRender();
                _targetForm?.Invalidate(true);
            }
            else if (_backdropType == FormBackdropType.Acrylic && !WindowsVersionHelper.IsWindows10OrGreater())
            {
                _ = CaptureDesktopBackgroundAsync();
            }
        }

        /// <summary>
        /// Cambio de DPI en caliente (WM_DPICHANGED). El borde, el overlay y el
        /// backdrop viven en píxeles físicos: se invalidan sus cachés, se
        /// re-aplican los efectos y se refresca la cadencia con el monitor actual.
        /// </summary>
        private void TargetForm_DpiChanged(object? sender, DpiChangedEventArgs e)
            => HandleDpiChange(e.DeviceDpiOld, e.DeviceDpiNew);

        /// <summary>
        /// Lógica común de cambio de DPI (real o simulado por diagnóstico).
        /// </summary>
        internal void HandleDpiChange(int oldDpi, int newDpi)
        {
            try
            {
                InvalidateCachedBorder();

                _d2dBlurHelper?.NotifyDpiChanged();
                ApplyModernEffects();
                _targetForm?.Invalidate(true);
                _d2dBlurHelper?.RequestRender();

                if (Environment.GetEnvironmentVariable("FWF_DUMP_BACKDROP") == "1")
                {
                    System.IO.File.AppendAllText(
                        System.IO.Path.Combine(System.IO.Path.GetTempPath(), "fwf-backdrop-log.txt"),
                        $"  dpi: {oldDpi} -> {newDpi} " +
                        $"form={_targetForm?.Width}x{_targetForm?.Height}{Environment.NewLine}");
                }
            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"HandleDpiChange: {ex.Message}"); }
        }

        // ====================================================================
        // 🔥 W7/8 FALLBACK ACRYLIC (Intacto)
        // ====================================================================
        private async Task CaptureDesktopBackgroundAsync()
        {
            if (_targetForm == null || _targetForm.IsDisposed || _targetForm.Width <= 0 || _targetForm.Height <= 0) return;
            CancellationTokenSource? _captureCts = new CancellationTokenSource();
            var token = _captureCts.Token;

            double oldOpacity = 1.0;
            try
            {
                if (_targetForm.InvokeRequired)
                {
                    if (!_targetForm.IsHandleCreated || _targetForm.IsDisposed) return;
                    _targetForm.Invoke(new Action(() =>
                    {
                        if (_targetForm.IsDisposed) return;
                        oldOpacity = _targetForm.Opacity;
                        _targetForm.Opacity = 0;
                    }));
                }
                else
                {
                    oldOpacity = _targetForm.Opacity;
                    _targetForm.Opacity = 0;
                }

                if (token.IsCancellationRequested) return;
                Color captureTint = Color.FromArgb(150, 20, 20, 20);

                // Aquí deberías tener tu AcrylicHelper. Si no, quita este bloque W7.
                // Bitmap newBlur = await AcrylicHelper.CaptureBackdropAsync(...);
                // ApplyCapturedBackdrop(newBlur, oldOpacity);
                _targetForm.Opacity = oldOpacity;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"CaptureDesktopBackgroundAsync: {ex.Message}");
            }
        }

        private void ApplyCapturedBackdrop(Bitmap newBlur, double oldOpacity)
        {
            if (_targetForm == null || _targetForm.IsDisposed)
            {
                newBlur?.Dispose();
                return;
            }
            _targetForm.Opacity = oldOpacity;
            lock (_backdropLock)
            {
                _desktopAcrylicCache?.Dispose();
                _desktopAcrylicCache = newBlur;
            }
            _targetForm.Invalidate();
        }

        private void TargetForm_PaintDesktopAcrylic(object? sender, PaintEventArgs e)
        {
            lock (_backdropLock)
            {
                if (_desktopAcrylicCache != null)
                {
                    try { e.Graphics.DrawImageUnscaled(_desktopAcrylicCache, 0, 0); }
                    catch { }
                }
            }
        }

        private void SafeDispose<T>(ref T? obj) where T : class, IDisposable
        {
            try { obj?.Dispose(); } catch { } finally { obj = null; }
        }

        // ====================================================================
        // BACKDROP CPU → BackgroundImage del form (Bug A)
        // --------------------------------------------------------------------
        // El blur se dibuja en el HWND del form, pero cada control hijo es un
        // HWND opaco: no puede ver esa superficie. WinForms resuelve la
        // transparencia repintando el fondo del padre, así que si el padre
        // expone el blur como BackgroundImage, los halos de los hijos dejan
        // de mostrar el BackColor negro y muestran el backdrop real.
        // ====================================================================
        private void OnBlurBackdrop(byte[] pixels, int w, int h)
        {
            Form? form = _targetForm;
            if (_nativeBlurActive ||
                form == null || form.IsDisposed || !form.IsHandleCreated || w <= 0 || h <= 0)
            {
                _d2dBlurHelper?.ReleaseBackdropBuffer(pixels);
                return;
            }

            // Coalescer: si la UI todavía no aplicó el frame anterior, se
            // descarta y se queda el más reciente. Sin esto, a 120 Hz se
            // inunda el message loop con BeginInvoke y WM_PAINT (prioridad
            // baja) no se procesa: el backdrop se congela hasta mover la
            // ventana, que es cuando el arrastre fuerza Update().
            var frame = new BlurFrame(pixels, w, h);
            BlurFrame? previous = Interlocked.Exchange(ref _pendingBlurFrame, frame);
            if (previous != null)
                _d2dBlurHelper?.ReleaseBackdropBuffer(previous.Pixels);

            if (Interlocked.Exchange(ref _blurApplyScheduled, 1) == 0)
            {
                try
                {
                    form.BeginInvoke(new Action(ApplyPendingBlurBackdrop));
                }
                catch
                {
                    Volatile.Write(ref _blurApplyScheduled, 0);
                    BlurFrame? dropped = Interlocked.Exchange(ref _pendingBlurFrame, null);
                    if (dropped != null)
                        _d2dBlurHelper?.ReleaseBackdropBuffer(dropped.Pixels);
                }
            }
        }

        private void ApplyPendingBlurBackdrop()
        {
            BlurFrame? frame = Interlocked.Exchange(ref _pendingBlurFrame, null);
            if (frame != null)
            {
                // Un frame que llegó tarde (justo al entrar al blur nativo) no
                // debe volver a tapar el material de DWM.
                if (_nativeBlurActive)
                    _d2dBlurHelper?.ReleaseBackdropBuffer(frame.Pixels);
                else
                    ApplyBlurBackdrop(frame.Pixels, frame.Width, frame.Height);
            }
            Volatile.Write(ref _blurApplyScheduled, 0);

            // Si llegó un frame mientras se aplicaba, programar el siguiente.
            if (Volatile.Read(ref _pendingBlurFrame) != null &&
                Interlocked.Exchange(ref _blurApplyScheduled, 1) == 0)
            {
                try
                {
                    _targetForm?.BeginInvoke(new Action(ApplyPendingBlurBackdrop));
                }
                catch
                {
                    Volatile.Write(ref _blurApplyScheduled, 0);
                    BlurFrame? dropped = Interlocked.Exchange(ref _pendingBlurFrame, null);
                    if (dropped != null)
                        _d2dBlurHelper?.ReleaseBackdropBuffer(dropped.Pixels);
                }
            }
        }

        private void ApplyBlurBackdrop(byte[] pixels, int w, int h)
        {
            bool released = false;
            try
            {
                Form? form = _targetForm;
                if (form == null || form.IsDisposed || _backdropType != FormBackdropType.Blur || _disposed ||
                    _nativeBlurActive) return;

                // Si el usuario puso una imagen nueva mientras el blur custom
                // estaba activo, guardarla/layout ANTES de reemplazarla por el
                // frame. Se hace antes de recrear el bitmap para no confundir
                // el frame viejo (ya sustituido) con una imagen del usuario.
                CaptureUserBackgroundImage();

                if (_blurBackdropBitmap == null || _blurBackdropBitmap.Width != w || _blurBackdropBitmap.Height != h)
                {
                    // Crear el nuevo ANTES de liberar el viejo: si la reserva
                    // falla, el BackgroundImage no queda apuntando a un bitmap
                    // ya dispuesto.
                    var replacement = new Bitmap(w, h, PixelFormat.Format32bppRgb);
                    SafeDispose(ref _blurBackdropBitmap);
                    _blurBackdropBitmap = replacement;
                }

                BitmapData data = _blurBackdropBitmap.LockBits(
                    new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
                try
                {
                    int rowBytes = w * 4;
                    if (data.Stride == rowBytes)
                    {
                        Marshal.Copy(pixels, 0, data.Scan0, w * h * 4);
                    }
                    else
                    {
                        for (int y = 0; y < h; y++)
                            Marshal.Copy(pixels, y * rowBytes, IntPtr.Add(data.Scan0, y * data.Stride), rowBytes);
                    }
                }
                finally { _blurBackdropBitmap.UnlockBits(data); }

                // El frame ya está copiado al Bitmap: liberamos el slot antes de
                // pintar para que el worker prepare el siguiente en paralelo.
                _d2dBlurHelper?.ReleaseBackdropBuffer(pixels);
                released = true;

                if (!ReferenceEquals(form.BackgroundImage, _blurBackdropBitmap))
                {
                    // El frame llega reducido (2–4×) y se escala al pintar.
                    form.BackgroundImageLayout = ImageLayout.Stretch;
                    form.BackgroundImage = _blurBackdropBitmap;

                    if (!_backdropLogged && Environment.GetEnvironmentVariable("FWF_DUMP_BACKDROP") == "1")
                    {
                        _backdropLogged = true;
                        try
                        {
                            System.IO.File.AppendAllText(
                                System.IO.Path.Combine(System.IO.Path.GetTempPath(), "fwf-backdrop-log.txt"),
                                $"{DateTime.Now:HH:mm:ss.fff} BackgroundImage asignado {w}x{h} form={form.Width}x{form.Height} dpi={form.DeviceDpi}{Environment.NewLine}");
                        }
                        catch { }
                    }
                }

                // El backdrop es ahora la ÚNICA superficie de vidrio de la
                // ventana, así que form y hijos deben repintar con el mismo
                // bitmap. `Invalidate(true)` propaga a TODOS los hijos (incluidos
                // los nativos transparentes y los ModernControlBase que no son
                // FluentElement): su InvokePaintBackground(Parent) vuelve a leer
                // el BackgroundImage y el halo queda idéntico al resto del fondo.
                // El bitmap llega reducido (2–4×) y `BackgroundImageLayout =
                // Stretch` lo escala al pintar: no hay upscale a resolución
                // completa en el worker.
                form.Invalidate(true);
                // Paint síncrono obligatorio: con el coalescer ya se aplica un
                // solo frame por vuelta del message loop, y Update() garantiza
                // que el fondo se pinte aunque el worker siga encolando
                // callbacks a 120 Hz (WM_PAINT tiene prioridad baja y se moría
                // de hambre: el backdrop quedaba congelado hasta mover).
                form.Update();

                // Diagnóstico de cadencia: frames de backdrop por segundo.
                if (Environment.GetEnvironmentVariable("FWF_DUMP_BACKDROP") == "1")
                {
                    _backdropFrames++;
                    long nowMs = Environment.TickCount64;
                    if (_backdropFpsWindowStart == 0) _backdropFpsWindowStart = nowMs;
                    else if (nowMs - _backdropFpsWindowStart >= 1000)
                    {
                        System.IO.File.AppendAllText(
                            System.IO.Path.Combine(System.IO.Path.GetTempPath(), "fwf-backdrop-log.txt"),
                            $"{DateTime.Now:HH:mm:ss.fff} backdrop fps={_backdropFrames * 1000.0 / (nowMs - _backdropFpsWindowStart):0.0}{Environment.NewLine}");
                        _backdropFrames = 0;
                        _backdropFpsWindowStart = nowMs;
                    }
                }

                // Diagnóstico: renderiza la composición real (form + hijos) a PNG,
                // sin pasar por la captura de pantalla que WDA bloquea.
                if (!_compositionDumped && Environment.GetEnvironmentVariable("FWF_DUMP_FORM") == "1")
                {
                    _compositionDumped = true;
                    try { form.BeginInvoke(new Action(() => DumpComposition(form))); } catch { }
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"ApplyBlurBackdrop: {ex.Message}");
            }
            finally
            {
                if (!released) _d2dBlurHelper?.ReleaseBackdropBuffer(pixels);
            }
        }

        private void ClearBlurBackdrop(bool disableNative = true, bool restoreBackground = true)
        {
            // Un frame pendiente ya no se va a aplicar: devolver el slot al
            // worker y permitir que un futuro Blur vuelva a programar el apply.
            DropPendingBlurFrame();

            // Al salir de Blur, retirar el material nativo: el form vuelve a su
            // fondo normal (o al de Acrylic/None). Desde el modo nativo se llama
            // con disableNative:false/restoreBackground:false para limpiar el
            // frame custom previo sin apagar el vidrio ni devolver la imagen.
            if (disableNative && _nativeBlurActive)
            {
                _nativeBlurActive = false;
                DisableNativeBlur();
            }

            _d2dBlurHelper?.SetSuspended(false);

            Form? form = _targetForm;
            try
            {
                if (form != null && !form.IsDisposed && ReferenceEquals(form.BackgroundImage, _blurBackdropBitmap))
                    form.BackgroundImage = null;

                // Al salir de Blur, los FluentElement recuperan su color original.
                // Se hace aunque el form ya esté dispuesto: RestoreControlsTransparency
                // ignora los controles desechados y limpia la lista.
                RestoreControlsTransparency();
            }
            catch { }

            SafeDispose(ref _blurBackdropBitmap);
            if (restoreBackground)
                RestoreUserBackgroundImage();
            _backdropLogged = false;
            _compositionDumped = false;
        }

        /// <summary>
        /// Diagnóstico (FWF_DUMP_FORM=1): vuelca a PNG la composición WinForms
        /// real —fondo del form + cada control hijo— para poder inspeccionar los
        /// halos sin depender de una captura de pantalla (WDA la bloquea).
        /// </summary>
        private static void DumpComposition(Form form)
        {
            try
            {
                if (form.IsDisposed || !form.IsHandleCreated) return;
                int w = Math.Max(1, form.ClientSize.Width);
                int h = Math.Max(1, form.ClientSize.Height);

                using var bmp = new Bitmap(w, h, PixelFormat.Format32bppRgb);
                form.DrawToBitmap(bmp, new Rectangle(0, 0, w, h));
                bmp.Save(
                    System.IO.Path.Combine(System.IO.Path.GetTempPath(), "fwf-form.png"),
                    ImageFormat.Png);

                System.IO.File.AppendAllText(
                    System.IO.Path.Combine(System.IO.Path.GetTempPath(), "fwf-backdrop-log.txt"),
                    $"{DateTime.Now:HH:mm:ss.fff} composicion volcada {w}x{h}{Environment.NewLine}");

                LogChildControls(form, 0);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"DumpComposition: {ex.Message}");
            }
        }

        /// <summary>
        /// Los controles nativos (Label, Panel, ...) heredan el `BackColor` negro
        /// del formulario y pintan un rectángulo opaco que tapa el backdrop. Si
        /// no tienen un color propio y soportan fondo transparente, los pasamos
        /// a `Transparent`: así `InvokePaintBackground(Parent)` dibuja el
        /// `BackgroundImage` del padre (el mismo blur) en vez del negro.
        /// Los controles que no soportan transparencia se dejan intactos.
        /// Al salir del backdrop, los que solo heredaban el color del form se
        /// resetean (`Color.Empty`) para que vuelvan a heredar el fondo
        /// restaurado; los que tenían un color explícito recuperan ese color.
        /// </summary>
        private void AdaptNativeControlsToBackdrop(Control parent, Color formBackColor)
        {
            foreach (Control child in parent.Controls)
            {
                try
                {
                    if (!child.IsDisposed
                        && child.BackColor.A == 255
                        && child.BackColor.ToArgb() == formBackColor.ToArgb())
                    {
                        // Ambiental: no tenía BackColor propio; al salir debe
                        // volver a heredar el del form (ResetBackColor).
                        // Explícito: se guarda su color real para devolverlo.
                        if (!_opaqueControls.Any(x => ReferenceEquals(x.Control, child)))
                        {
                            // ShouldSerializeBackColor es protected: el
                            // descriptor dice si el color se fijó explícitamente
                            // o solo se hereda del padre.
                            PropertyDescriptor? backColor =
                                TypeDescriptor.GetProperties(child).Find(nameof(Control.BackColor), false);
                            bool explicitColor = backColor == null || backColor.ShouldSerializeValue(child);
                            _opaqueControls.Add((child, explicitColor ? child.BackColor : Color.Empty));
                        }
                        child.BackColor = Color.Transparent;
                    }
                }
                catch { /* el control no soporta transparencia: se deja igual */ }

                if (child.Controls.Count > 0)
                    AdaptNativeControlsToBackdrop(child, formBackColor);
            }
        }

        /// <summary>Controles a los que se cambió el `BackColor` y su color original.</summary>
        private readonly List<(Control Control, Color Original)> _opaqueControls = new();

        /// <summary>
        /// Pone `BackColor` opaco a los `FluentElement` para que WinForms no
        /// repinte el form entero debajo de cada hijo "transparente". El control
        /// ya compone el fondo del padre en su propio buffer (`OnPaint` →
        /// `InvokePaintBackground`), así que ese repintado del padre era
        /// trabajo duplicado: 8 paints del form por frame → 2 (medido).
        /// Se excluyen `ModernGlassPanel` y `ModernThemeToggle`, que sí
        /// dependen de `BackColor.Transparent` para su propia composición.
        /// </summary>
        private void MakeControlsOpaque(Control parent, Color color)
        {
            foreach (Control child in parent.Controls)
            {
                try
                {
                    if (child is Custom_Controls.FluentElement)
                    {
                        if (!_opaqueControls.Any(x => ReferenceEquals(x.Control, child)))
                            _opaqueControls.Add((child, child.BackColor));
                        child.BackColor = color;
                    }
                }
                catch { }
                if (child.Controls.Count > 0) MakeControlsOpaque(child, color);
            }
        }

        /// <summary>
        /// Restaura el `BackColor` de los controles adaptados: los ambientales
        /// vuelven a heredar del form y los explícitos recuperan su color.
        /// </summary>
        private void RestoreControlsTransparency()
        {
            foreach (var (control, original) in _opaqueControls)
            {
                try
                {
                    if (control.IsDisposed) continue;
                    if (original.IsEmpty)
                        control.ResetBackColor();
                    else
                        control.BackColor = original;
                }
                catch { }
            }
            _opaqueControls.Clear();
        }

        /// <summary>
        /// Diagnóstico: lista los controles hijos con bounds y color de fondo,
        /// para identificar quién no está tomando el backdrop (controles nativos).
        /// </summary>
        private static void LogChildControls(Control parent, int depth)
        {
            if (depth > 3) return;
            string path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "fwf-backdrop-log.txt");
            foreach (Control c in parent.Controls)
            {
                try
                {
                    System.IO.File.AppendAllText(path,
                        $"  {new string(' ', depth * 2)}{c.GetType().Name} bounds={c.Bounds} back={c.BackColor}({c.BackColor.A}) visible={c.Visible}{Environment.NewLine}");
                }
                catch { }
                if (c.Controls.Count > 0) LogChildControls(c, depth + 1);
            }
        }

        /// <summary>
        /// El fondo completo de la ventana se repinta cuando llega un backdrop
        /// nuevo. Sin buffer doble eso produce flicker. `Control.DoubleBuffered`
        /// es protegido, así que lo activamos por reflexión y solo para el form
        /// objetivo (no cambia la API pública ni toca los controles hijos).
        /// </summary>
        private static void EnableDoubleBuffering(Form form)
        {
            try
            {
                var prop = typeof(Control).GetProperty(
                    "DoubleBuffered",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                prop?.SetValue(form, true, null);
            }
            catch { }
        }

        protected override void Dispose(bool disposing)
        {
            _disposed = true;
            if (disposing)
            {
                UnsubscribeTargetForm();
                if (_dragControl != null)
                {
                    _dragControl.MouseDown -= AutoDrag_MouseDown;
                }

                // El overlay referencia el SKBitmap del borde: liberarlo antes
                // de la caché evita que un RefreshLayer encolado lea memoria
                // nativa ya dispuesta.
                DisposeOverlay();

                SafeDispose(ref _skSharedPaint);
                SafeDispose(ref _borderPresentationBitmap);
                SafeDispose(ref _skBorderBitmap);

                lock (_backdropLock)
                {
                    SafeDispose(ref _desktopAcrylicCache);
                }

                // Un frame pendiente pertenece a un slot del worker: devolverlo
                // antes de destruir el helper para no filtrar el buffer.
                DropPendingBlurFrame();

                // Si el manager muere con material nativo activo (Blur o
                // Acrylic), no dejarlo pegado en un form que sigue vivo.
                if (_nativeBlurActive || _appliedMaterial != AppliedMaterial.None)
                {
                    DisableNativeBlur();
                }

                // 🗑️ APAGANDO Y DESCONECTANDO EL MOTOR GPU
                _d2dBlurHelper?.Dispose();
                _d2dBlurHelper = null;

                if (_moveWatchdogTimer != null)
                {
                    _moveWatchdogTimer.Stop();
                    _moveWatchdogTimer.Dispose();
                    _moveWatchdogTimer = null;
                }

                if (_fakeDpiTimer != null)
                {
                    _fakeDpiTimer.Stop();
                    _fakeDpiTimer.Dispose();
                    _fakeDpiTimer = null;
                }

                _targetForm = null;
                GC.SuppressFinalize(this);
            }
            base.Dispose(disposing);
        }

        // 🔥 INYECCIÓN: Interceptor de Mensajes del Sistema (Zero-Lag)
        private class FormMessageHook : NativeWindow, IDisposable
        {
            private readonly ModernFormManager _manager;
            private Form? _form;
            private const int WM_DISPLAYCHANGE = 0x007E;
            private const int WM_SIZING = 0x0214;
            private const int WM_MOVING = 0x0216;
            private const int WM_ENTERSIZEMOVE = 0x0231;
            private const int WM_EXITSIZEMOVE = 0x0232;

            public FormMessageHook(Form form, ModernFormManager manager)
            {
                _manager = manager;
                _form = form;
                form.HandleCreated += OnFormHandleCreated;
                form.HandleDestroyed += OnFormHandleDestroyed;
                if (form.IsHandleCreated) AssignHandle(form.Handle);
            }

            private void OnFormHandleCreated(object? sender, EventArgs e)
            {
                Form? form = _form;
                if (form == null || form.IsDisposed || !form.IsHandleCreated) return;
                try { AssignHandle(form.Handle); }
                catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"FormMessageHook.AssignHandle: {ex.Message}"); }
            }

            private void OnFormHandleDestroyed(object? sender, EventArgs e) => ReleaseHandle();

            /// <summary>
            /// Suelta el HWND y las suscripciones al form. Sin esto, un
            /// HandleCreated posterior volvía a enganchar el hook muerto y
            /// mantenía vivo al manager tras Dispose o reasignación.
            /// </summary>
            public void Dispose()
            {
                Form? form = _form;
                _form = null;
                if (form != null)
                {
                    try { form.HandleCreated -= OnFormHandleCreated; } catch { }
                    try { form.HandleDestroyed -= OnFormHandleDestroyed; } catch { }
                }
                ReleaseHandle();
            }

            protected override void WndProc(ref Message m)
            {
                // Durante el movimiento/redimensionado, el blur custom sigue el
                // refresco del monitor; el hook solo detecta el bucle modal para
                // pausar la captura en reposo y reajustar la cadencia si el
                // arrastre cruza a otro monitor.
                if (m.Msg == WM_ENTERSIZEMOVE) _manager.OnMoveBegin();
                else if (m.Msg == WM_EXITSIZEMOVE) _manager.OnMoveEnd();
                else if (m.Msg == WM_MOVING || m.Msg == WM_SIZING) _manager.OnMoveActivity();
                else if (m.Msg == WM_DISPLAYCHANGE) _manager.OnDisplayChange();

                // No forzamos un render sincrónico aquí: ExecuteRender toma el
                // lock del motor y bloqueaba el hilo UI detrás del blur en cada
                // mensaje de movimiento. El hilo de render ya corre a 8 ms y su
                // cadencia la marca `BackdropIntervalMs` + el backpressure real.
                base.WndProc(ref m);
            }
        }

        private static class NativeMethods
        {
            private const string User32Lib = "user32.dll";
            private const string DwmapiLib = "dwmapi.dll";
            private const string Gdi32Lib = "gdi32.dll";

            public const int WM_NCLBUTTONDOWN = 0xA1;
            public const int HT_CAPTION = 0x2;

            public const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
            public const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
            public const int DWMWA_SYSTEMBACKDROP_TYPE = 38;
            public const int DWMWA_MICA_EFFECT = 1029;
            public const int DWMWCP_ROUND = 2;
            public const int DWMWCP_DONOTROUND = 1;

            public const int ACCENT_ENABLE_BLURBEHIND = 3;
            public const int ACCENT_ENABLE_ACRYLICBLURBEHIND = 4;
            public const int ACCENT_DISABLED = 0;
            [StructLayout(LayoutKind.Sequential)]
            public struct AccentPolicy
            {
                public int AccentState;
                public int AccentFlags;
                public int GradientColor;
                public int AnimationId;
            }

            public enum WindowCompositionAttribute
            {
                WCA_ACCENT_POLICY = 19
            }

            [StructLayout(LayoutKind.Sequential)]
            public struct WindowCompositionAttributeData
            {
                public WindowCompositionAttribute Attribute;
                public IntPtr Data;
                public int SizeOfData;
            }

            [DllImport(User32Lib)]
            public static extern int SetWindowCompositionAttribute(IntPtr hwnd, ref WindowCompositionAttributeData data);
            [StructLayout(LayoutKind.Sequential)]
            public struct MARGINS
            {
                public int cxLeftWidth;
                public int cxRightWidth;
                public int cyTopHeight;
                public int cyBottomHeight;
            }

            [DllImport(User32Lib)]
            public static extern int SendMessage(IntPtr hWnd, int Msg, int wParam, int lParam);
            [DllImport(User32Lib)]
            public static extern bool ReleaseCapture();
            [DllImport(DwmapiLib)]
            public static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);
            [DllImport(DwmapiLib)]
            public static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref MARGINS pMarInset);
            [DllImport(Gdi32Lib)]
            public static extern IntPtr CreateRoundRectRgn(int nLeftRect, int nTopRect, int nRightRect, int nBottomRect, int nWidthEllipse, int nHeightEllipse);
            [DllImport(Gdi32Lib)]
            public static extern bool DeleteObject(IntPtr hObject);
        }
    }

    public sealed class ModernFormOverlay : Form
    {
        private readonly Form _owner;
        private readonly object _refreshLock = new();
        private int _lastRefreshMs = 0;
        private const int MinRefreshMs = 16;

        private SKBitmap? _skBorderBitmapCache = null;

        public ModernFormOverlay(Form owner)
        {
            _owner = owner ?? throw new ArgumentNullException(nameof(owner));
            this.FormBorderStyle = FormBorderStyle.None;
            this.ShowInTaskbar = false;
            this.StartPosition = FormStartPosition.Manual;
            this.AutoScaleMode = AutoScaleMode.None;
            // Handlers con nombre: las lambdas anónimas dejaban al owner
            // reteniendo el overlay aunque el manager lo liberase.
            _owner.LocationChanged += OnOwnerLocationChanged;
            _owner.SizeChanged += OnOwnerSizeChanged;
            // Cambio de DPI: el overlay no se autoescala (AutoScaleMode.None),
            // así que hay que resincronizar bounds con el owner. El bitmap nuevo
            // lo empuja el manager al reconstruir el borde.
            _owner.DpiChanged += OnOwnerDpiChanged;
            _owner.VisibleChanged += OnOwnerVisibleChanged;
            // 🔥 FIX FANTASMA: destruir el overlay cuando el owner muere
            _owner.FormClosed += OnOwnerFormClosed;
            _owner.Disposed += OnOwnerDisposed;
            this.Owner = _owner;
        }

        private void OnOwnerLocationChanged(object? sender, EventArgs e) => UpdateLocation();

        private void OnOwnerSizeChanged(object? sender, EventArgs e) => UpdateSize();

        private void OnOwnerDpiChanged(object? sender, DpiChangedEventArgs e)
        {
            UpdateLocation();
            UpdateSize();
        }

        private void OnOwnerVisibleChanged(object? sender, EventArgs e)
        {
            if (!_owner.IsDisposed)
                this.Visible = _owner.Visible && _skBorderBitmapCache != null;
        }

        private void OnOwnerFormClosed(object? sender, FormClosedEventArgs e) => Dispose();

        private void OnOwnerDisposed(object? sender, EventArgs e) => Dispose();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                try
                {
                    _owner.LocationChanged -= OnOwnerLocationChanged;
                    _owner.SizeChanged -= OnOwnerSizeChanged;
                    _owner.DpiChanged -= OnOwnerDpiChanged;
                    _owner.VisibleChanged -= OnOwnerVisibleChanged;
                    _owner.FormClosed -= OnOwnerFormClosed;
                    _owner.Disposed -= OnOwnerDisposed;
                }
                catch { }
                // La caché apunta a un SKBitmap del manager: el manager la
                // vuelve a empujar al reconstruir el borde.
                _skBorderBitmapCache = null;
            }
            base.Dispose(disposing);
        }

        private void UpdateLocation()
        {
            if (this.Location != _owner.Location)
                this.Location = _owner.Location;
        }

        private void UpdateSize()
        {
            if (this.Size != _owner.Size)
                this.Size = _owner.Size;
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= 0x00080000;
                cp.ExStyle |= 0x00000020;
                cp.ExStyle |= 0x08000000;
                return cp;
            }
        }

        public void SetSkiaBitmapForOverlay(SKBitmap sk)
        {
            _skBorderBitmapCache = sk;
            // Este bitmap se empuja solo cuando el borde se reconstruye. El
            // throttle podía descartar justo ese refresco y dejar el overlay
            // con el frame anterior; aquí siempre debe llegar.
            RequestRefresh(force: true);
            // Si el borde vuelve tras haberse ocultado, mostrar ya con la
            // superficie nueva compuesta (evita el flash del frame viejo).
            if (!this.IsDisposed && _owner.Visible && !this.Visible)
                this.Visible = true;
        }

        /// <summary>
        /// Suelta la referencia al bitmap del manager sin ocultar la ventana.
        /// Se usa durante un rebuild (resize/DPI), donde ocultar y volver a
        /// mostrar en cada frame provocaría churn de ShowWindow.
        /// </summary>
        public void DetachSkiaBitmapForOverlay()
        {
            _skBorderBitmapCache = null;
        }

        /// <summary>
        /// Suelta la referencia al bitmap del manager y oculta la ventana: el
        /// layered window conserva el último contenido aunque la caché sea null.
        /// </summary>
        public void ClearSkiaBitmapForOverlay()
        {
            DetachSkiaBitmapForOverlay();
            if (!this.IsDisposed && this.Visible)
                this.Visible = false;
        }

        private void RequestRefresh(bool force = false)
        {
            lock (_refreshLock)
            {
                int now = Environment.TickCount;
                if (!force && now - _lastRefreshMs < MinRefreshMs) return;
                _lastRefreshMs = now;
            }
            if (this.IsDisposed) return;
            if (this.InvokeRequired)
                this.BeginInvoke((Action)(() => RefreshLayer()));
            else
                RefreshLayer();
        }

        public void RefreshLayer()
        {
            if (this.IsDisposed) return;
            if (_skBorderBitmapCache == null) return;

            if (this.InvokeRequired)
            {
                if (!this.IsHandleCreated || this.IsDisposed) return;
                this.BeginInvoke((Action)(() => RefreshLayer()));
                return;
            }

            try { this.Left = this.Owner?.Left ?? this.Left; this.Top = this.Owner?.Top ?? this.Top; } catch { }

            SKBitmap sk = _skBorderBitmapCache;
            int w = sk.Width;
            int h = sk.Height;
            if (w <= 0 || h <= 0) return;

            // El bitmap del borde se construye con _targetForm.Width/Height,
            // que YA están en píxeles físicos. Multiplicarlo otra vez por el
            // DPI generaba un overlay 1.25x más grande que el form, anclado en
            // su esquina: al mover la ventana asomaba por la derecha y por
            // abajo (el artefacto reportado).
            int physW = w;
            int physH = h;

            if (physW <= 0 || physH <= 0) return;

            NativeMethodsOverlay.BITMAPINFO bmi = new NativeMethodsOverlay.BITMAPINFO();
            bmi.bmiHeader.biSize = (uint)Marshal.SizeOf<NativeMethodsOverlay.BITMAPINFOHEADER>();
            bmi.bmiHeader.biWidth = physW;
            bmi.bmiHeader.biHeight = -physH;
            bmi.bmiHeader.biPlanes = 1;
            bmi.bmiHeader.biBitCount = 32;
            bmi.bmiHeader.biCompression = 0;
            IntPtr dibBits = IntPtr.Zero;
            IntPtr hBitmap = IntPtr.Zero;
            IntPtr memDc = IntPtr.Zero;
            IntPtr screenDc = IntPtr.Zero;
            IntPtr oldBmp = IntPtr.Zero;
            try
            {
                screenDc = NativeMethodsOverlay.GetDC(IntPtr.Zero);
                memDc = NativeMethodsOverlay.CreateCompatibleDC(screenDc);
                hBitmap = NativeMethodsOverlay.CreateDIBSection(memDc, ref bmi, 0, out dibBits, IntPtr.Zero, 0);
                if (hBitmap == IntPtr.Zero || dibBits == IntPtr.Zero) return;

                int bytes = physW * physH * 4;
                byte[] tmp = ArrayPool<byte>.Shared.Rent(bytes);
                try
                {
                    IntPtr skPtr = sk.GetPixels();
                    if (skPtr == IntPtr.Zero) return;

                    int skStride = sk.RowBytes;
                    if (skStride == physW * 4)
                    {
                        Marshal.Copy(skPtr, tmp, 0, bytes);
                    }
                    else
                    {
                        for (int y = 0; y < h; y++)
                        {
                            IntPtr rowSrc = IntPtr.Add(skPtr, y * skStride);
                            int copyLen = Math.Min(skStride, physW * 4);
                            Marshal.Copy(rowSrc, tmp, y * physW * 4, copyLen);
                        }
                    }

                    Marshal.Copy(tmp, 0, dibBits, bytes);
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(tmp, false);
                }

                oldBmp = NativeMethodsOverlay.SelectObject(memDc, hBitmap);
                NativeMethodsOverlay.BLENDFUNCTION blend = new NativeMethodsOverlay.BLENDFUNCTION
                {
                    BlendOp = 0x00,
                    BlendFlags = 0,
                    SourceConstantAlpha = 255,
                    AlphaFormat = 0x01
                };
                NativeMethodsOverlay.POINT topPos = new NativeMethodsOverlay.POINT(this.Left, this.Top);
                NativeMethodsOverlay.SIZE size = new NativeMethodsOverlay.SIZE(physW, physH);
                NativeMethodsOverlay.POINT src = new NativeMethodsOverlay.POINT(0, 0);
                NativeMethodsOverlay.UpdateLayeredWindow(
                    this.Handle, screenDc, ref topPos, ref size, memDc,
                    ref src, 0, ref blend, 2);
            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"RefreshLayer Error: {ex.Message}"); }
            finally
            {
                if (oldBmp != IntPtr.Zero) NativeMethodsOverlay.SelectObject(memDc, oldBmp);
                if (hBitmap != IntPtr.Zero) NativeMethodsOverlay.DeleteObject(hBitmap);
                if (memDc != IntPtr.Zero) NativeMethodsOverlay.DeleteDC(memDc);
                if (screenDc != IntPtr.Zero) NativeMethodsOverlay.ReleaseDC(IntPtr.Zero, screenDc);
            }
        }

        private static class NativeMethodsOverlay
        {
            [StructLayout(LayoutKind.Sequential)]
            public struct POINT { public int x; public int y; public POINT(int x, int y) { this.x = x; this.y = y; } }

            [StructLayout(LayoutKind.Sequential)]
            public struct SIZE { public int cx; public int cy; public SIZE(int cx, int cy) { this.cx = cx; this.cy = cy; } }

            [StructLayout(LayoutKind.Sequential, Pack = 1)]
            public struct BLENDFUNCTION { public byte BlendOp; public byte BlendFlags; public byte SourceConstantAlpha; public byte AlphaFormat; }

            [StructLayout(LayoutKind.Sequential)]
            public struct BITMAPINFOHEADER
            {
                public uint biSize;
                public int biWidth;
                public int biHeight;
                public ushort biPlanes;
                public ushort biBitCount;
                public uint biCompression;
                public uint biSizeImage;
                public int biXPelsPerMeter;
                public int biYPelsPerMeter;
                public uint biClrUsed;
                public uint biClrImportant;
            }

            [StructLayout(LayoutKind.Sequential)]
            public struct BITMAPINFO
            {
                public BITMAPINFOHEADER bmiHeader;
                public uint bmiColors;
            }

            [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
            public static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr hdcDst, ref POINT pptDst, ref SIZE psize, IntPtr hdcSrc, ref POINT pptSrc, uint crKey, ref BLENDFUNCTION pblend, uint dwFlags);
            [DllImport("user32.dll")] public static extern IntPtr GetDC(IntPtr hWnd);
            [DllImport("user32.dll")] public static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);
            [DllImport("gdi32.dll")] public static extern IntPtr CreateCompatibleDC(IntPtr hDC);
            [DllImport("gdi32.dll")] public static extern bool DeleteDC(IntPtr hdc);
            [DllImport("gdi32.dll")] public static extern IntPtr SelectObject(IntPtr hDC, IntPtr hObject);
            [DllImport("gdi32.dll")] public static extern bool DeleteObject(IntPtr hObject);

            [DllImport("gdi32.dll")]
            public static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFO pbmi, uint iUsage, out IntPtr ppvBits, IntPtr hSection, uint dwOffset);
        }
    }
}