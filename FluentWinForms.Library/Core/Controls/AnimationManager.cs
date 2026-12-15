#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace FluentWinForms.Core
{
    // -------------------------------------------------------------------------
    // AnimationManager vMax 
    // - Dedicated Render Thread (Cero sobrecarga de Async/Await).
    // - Copy-On-Write Subscriber Array (Cero Locks en el Render Loop para 1000+ items).
    // - ManualResetEventSlim (Cero Allocations en ForceFrame).
    // - WinMM Timer Hack con Lifecycle Safe-Exit.
    // - Compatibilidad total .NET Framework 4.8 y .NET Core/5/6/8+.
    // -------------------------------------------------------------------------
    public static class AnimationManager
    {
        public enum FpsMode { Fps60 = 60, Fps120 = 120, Unlocked = 0 }

        // HACK DE KERNEL: Precisión de 1ms en Windows
        [DllImport("winmm.dll", EntryPoint = "timeBeginPeriod", SetLastError = true)]
        private static extern uint TimeBeginPeriod(uint uMilliseconds);

        [DllImport("winmm.dll", EntryPoint = "timeEndPeriod", SetLastError = true)]
        private static extern uint TimeEndPeriod(uint uMilliseconds);

        private static bool _timePeriodSet = false;
        private static readonly object _timeLock = new object();

        // COPY-ON-WRITE LIST (Lock-Free Render Loop)
        private static volatile WeakReference<ModernControlBase>[] _activeSubs = new WeakReference<ModernControlBase>[0];
        private static readonly List<WeakReference<ModernControlBase>> _subsMaster = new List<WeakReference<ModernControlBase>>();
        private static readonly object _lock = new object();

        // Control del Hilo Dedicado
        private static Thread? _renderThread;
        private static volatile bool _isRunning = false;

        // Generación del hilo: Stop la incrementa y el hilo anterior deja de
        // tocar el estado del nuevo (ni restaura la resolución de 1 ms).
        private static int _renderGeneration = 0;
        private static readonly object _lifecycleLock = new object();

        // Mientras un Stop espera al hilo saliente, _isRunning sigue true para
        // que un Start concurrente no cree un segundo hilo encima del que se
        // está apagando. Al terminar el Join, el propio Stop reactiva el
        // motor si entró un suscriptor en medio.
        private static bool _stopping = false;

        // Pacing en ticks para lectura atómica desde el hilo de render.
        // 0 = Unlocked. Arranca a 60 Hz hasta que el primer Register detecte
        // el refresco real del monitor.
        private static long _targetIntervalTicks = TimeSpan.TicksPerSecond / 60;

        // Tasa exacta publicada junto a los ticks: 59.94/119.88 no caben en
        // un int y el detector fraccional (QueryDisplayConfig) las conoce.
        private static double _targetHzExact = 60.0;

        // Auto-detección del refresco: se desactiva en cuanto la app fija
        // Mode explícitamente (ahí manda la configuración del usuario).
        private static volatile bool _autoRefresh = true;
        private static long _lastRefreshProbeTicks = 0;
        private static int _refreshProbeBusy = 0;
        private static int _probeQueued = 0;
        private static readonly long RefreshProbeIntervalTicks = Stopwatch.Frequency * 3; // 3 s

        // Nombre GDI del último monitor anclado. Lo resuelve Register en el
        // hilo UI; el bucle lo revalida cada 3 s con P/Invoke puro para
        // detectar cambios de modo del mismo monitor. Un cambio de monitor se
        // re-ancla en el siguiente Register (inicio de ráfaga).
        private static string? _autoAnchorDevice;

        // HWND del ancla (solo el handle, nunca el Control): permite re-anclar
        // el monitor desde el hilo de render con MonitorFromWindow.
        private static long _autoAnchorHwnd;

        // Modo fijado por la app: -1 = automático, 0 = Unlocked, 60/120 = fijo.
        // Mode NO deriva de los ticks detectados: el enum solo define 60/120 y
        // un panel de 144/165 Hz devolvería un valor indefinido (y Mode=Mode
        // lanzaría ArgumentOutOfRangeException).
        private static int _configuredMode = -1;

        // Época del pacing: cualquier cambio de configuración la incrementa y
        // un sondeo en vuelo descarta su resultado. El lock protege la
        // comprobación y la publicación final (evita el TOCTOU).
        private static int _pacingEpoch = 0;
        private static readonly object _pacingLock = new object();

        // ZERO-ALLOCATION WAKE (Reemplaza a los CancellationTokenSource)
        private static readonly ManualResetEventSlim _wakeEvent = new ManualResetEventSlim(false);

        // Housekeeping
        private const int CompactEveryTicks = 120;
        private static int _tickCounter = 0;

        // Recolección de seguridad fuera del tick: como máximo una vez cada
        // GcIdleFrameThreshold frames, y solo cuando el loop se detiene.
        private const int GcIdleFrameThreshold = 600;
        private static long _lastGcFrame = 0;

        // Adaptive behavior
        private static bool _adaptiveEnabled = true;
        private static double _adaptiveCpuThreshold = 0.70;
        private static int _adaptiveLowFps = 30;
        private static int _adaptiveVeryLowFps = 15;
        private static bool _pauseWhenAllHidden = true;

        // Thread tuning
        private static ThreadPriority _loopThreadPriority = ThreadPriority.AboveNormal;
        private static bool _setThreadPriority = true;
        private static bool _allowHighFpsOnBattery = false;

        private static long _lastForceFrameTicks = 0;
        private static long _forcedFrames = 0;

        // Métricas
        private static long _frames = 0;
        private static double _accDt = 0;
        private static long _frameDrops = 0;
        private static double _maxDt = 0;
        private static readonly object _metricsLock = new object();
        private static readonly Stopwatch _uptime = Stopwatch.StartNew();

        private const int FrameHistorySize = 1000;
        private static readonly double[] _frameTimes = new double[FrameHistorySize];
        private static int _frameTimeIndex = 0;

        public static event Action<double>? FrameTicked;

        // Seguro de vida a nivel de proceso para garantizar la restauración del sistema
        static AnimationManager()
        {
            AppDomain.CurrentDomain.ProcessExit += (s, e) => RestoreTimePeriod();
        }

        private static void SetTimePeriod()
        {
            lock (_timeLock)
            {
                if (!_timePeriodSet)
                {
                    try { TimeBeginPeriod(1); _timePeriodSet = true; } catch { }
                }
            }
        }

        private static void RestoreTimePeriod()
        {
            lock (_timeLock)
            {
                if (_timePeriodSet)
                {
                    try { TimeEndPeriod(1); _timePeriodSet = false; } catch { }
                }
            }
        }

        public interface ISystemMetricsProvider { double GetCpuLoad(); bool IsOnBattery(); }

        /// <summary>
        /// Proveedor por defecto sin dependencias externas: batería con
        /// GetSystemPowerStatus y CPU con el delta de GetSystemTimes.
        /// Muestrea como máximo una vez por segundo y nunca lanza, así el
        /// ahorro adaptativo funciona sin que la app inyecte nada.
        /// </summary>
        private sealed class DefaultMetricsProvider : ISystemMetricsProvider
        {
            private static readonly long SampleIntervalTicks = Stopwatch.Frequency; // 1 s
            private readonly object _sync = new object();
            private long _lastSample;
            private ulong _lastIdle;
            private ulong _lastKernel;
            private ulong _lastUser;
            private double _cpu;
            private bool _onBattery;

            public double GetCpuLoad() { Sample(); return Volatile.Read(ref _cpu); }
            public bool IsOnBattery() { Sample(); return _onBattery; }

            private void Sample()
            {
                long now = Stopwatch.GetTimestamp();
                if (now - Interlocked.Read(ref _lastSample) < SampleIntervalTicks) return;

                lock (_sync)
                {
                    now = Stopwatch.GetTimestamp();
                    if (now - _lastSample < SampleIntervalTicks) return;
                    _lastSample = now;

                    try
                    {
                        if (GetSystemTimes(out FileTime idle, out FileTime kernel, out FileTime user))
                        {
                            ulong i = ToUInt64(idle);
                            ulong k = ToUInt64(kernel);
                            ulong u = ToUInt64(user);
                            if (_lastKernel != 0 || _lastUser != 0)
                            {
                                // kernel ya incluye idle: el total es kernel+user.
                                ulong total = (k - _lastKernel) + (u - _lastUser);
                                ulong idleDelta = i - _lastIdle;
                                if (total > 0)
                                    _cpu = Math.Max(0.0, Math.Min(1.0,
                                        1.0 - (double)idleDelta / total));
                            }
                            _lastIdle = i;
                            _lastKernel = k;
                            _lastUser = u;
                        }
                    }
                    catch { /* el ahorro es best-effort */ }

                    try
                    {
                        if (GetSystemPowerStatus(out PowerStatus status))
                            _onBattery = status.ACLineStatus == 0;
                    }
                    catch { }
                }
            }

            private static ulong ToUInt64(FileTime value)
                => ((ulong)value.High << 32) | value.Low;

            [StructLayout(LayoutKind.Sequential)]
            private struct FileTime { public uint Low; public uint High; }

            [StructLayout(LayoutKind.Sequential)]
            private struct PowerStatus
            {
                public byte ACLineStatus;
                public byte BatteryFlag;
                public byte BatteryLifePercent;
                public byte Reserved1;
                public int BatteryLifeTime;
                public int BatteryFullLifeTime;
            }

            [DllImport("kernel32.dll", SetLastError = true)]
            private static extern bool GetSystemTimes(
                out FileTime idleTime, out FileTime kernelTime, out FileTime userTime);

            [DllImport("kernel32.dll")]
            private static extern bool GetSystemPowerStatus(out PowerStatus status);
        }

        private static ISystemMetricsProvider _metricsProvider = new DefaultMetricsProvider();

        public static void SetSystemMetricsProvider(ISystemMetricsProvider provider) => _metricsProvider = provider ?? new DefaultMetricsProvider();
        public static bool AllowHighFpsOnBattery { get => _allowHighFpsOnBattery; set => _allowHighFpsOnBattery = value; }
        public interface IHighFpsPreference { bool PreferHighFpsOnBattery { get; } }

        /// <summary>
        /// Ritmo configurado por la app. En modo automático devuelve
        /// <see cref="FpsMode.Unlocked"/>; la tasa efectiva está en
        /// <see cref="RefreshRateHz"/>. En automático, asignar
        /// <see cref="FpsMode.Unlocked"/> es un no-op (para no romper
        /// `Mode = Mode`): desactiva antes <see cref="AutoRefreshEnabled"/>
        /// para forzar Unlocked.
        /// </summary>
        public static FpsMode Mode
        {
            get
            {
                // En automático se reporta Unlocked: la tasa real está en
                // RefreshRateHz. Nunca se inventa un valor del enum.
                int configured = Volatile.Read(ref _configuredMode);
                return configured >= 0 ? (FpsMode)configured : FpsMode.Unlocked;
            }
            set
            {
                if (value != FpsMode.Unlocked && !Enum.IsDefined(typeof(FpsMode), value))
                    throw new ArgumentOutOfRangeException(nameof(value));

                // En automático el getter devuelve Unlocked. Asignar ese mismo
                // valor (p. ej. `Mode = Mode` o restaurar ajustes) no debe
                // apagar la detección ni dejar el loop a 1 ms: para forzar
                // Unlocked hay que desactivar antes AutoRefreshEnabled.
                // El lock cubre el check + la publicación frente al sondeo.
                lock (_pacingLock)
                {
                    if (_autoRefresh && value == Mode) return;

                    // Fijar Mode a mano desactiva la auto-detección: manda la
                    // app. La época invalida cualquier sondeo en vuelo.
                    _autoRefresh = false;
                    Volatile.Write(ref _configuredMode, (int)value);
                    Volatile.Write(ref _targetIntervalTicks,
                        value == FpsMode.Unlocked ? 0 : TimeSpan.TicksPerSecond / (int)value);
                    Volatile.Write(ref _targetHzExact,
                        value == FpsMode.Unlocked ? 0.0 : (int)value);
                    Interlocked.Increment(ref _pacingEpoch);
                }
            }
        }

        /// <summary>
        /// Reactiva (o desactiva) el pacing automático por refresco del
        /// monitor. Reactivarlo vuelve a Mode=Unlocked y aplica de inmediato
        /// el refresco detectado, sin esperar a la próxima ráfaga.
        /// </summary>
        public static bool AutoRefreshEnabled
        {
            get => _autoRefresh;
            set
            {
                lock (_pacingLock)
                {
                    _autoRefresh = value;
                    Interlocked.Increment(ref _pacingEpoch);
                    if (value)
                    {
                        Volatile.Write(ref _configuredMode, -1);
                        Interlocked.Exchange(ref _lastRefreshProbeTicks, 0);
                    }
                }

                if (value) RefreshPacingFromDevice();
            }
        }

        /// <summary>Refresco objetivo actual (0 si Unlocked).</summary>
        public static int RefreshRateHz
        {
            get
            {
                long ticks = Volatile.Read(ref _targetIntervalTicks);
                if (ticks <= 0) return 0;
                return (int)Math.Round((double)TimeSpan.TicksPerSecond / ticks);
            }
        }

        /// <summary>
        /// Refresco objetivo exacto (0 si Unlocked). A diferencia de
        /// <see cref="RefreshRateHz"/> conserva fracciones como 59.94 o 119.88.
        /// </summary>
        public static double RefreshRateExactHz => Volatile.Read(ref _targetHzExact);

        /// <summary>
        /// Resuelve el monitor del control (hilo UI) y ajusta el pacing. Se
        /// llama al registrar un control: un panel de 144 Hz debe animar a
        /// 144 y uno de 60 a 60, sin asumir 60 ni despertar cada ms.
        /// </summary>
        internal static void RefreshPacing(Control? anchor)
        {
            if (!_autoRefresh) return;

            try
            {
                if (RefreshRateDetector.TryGetDeviceName(anchor, out string? device) &&
                    !string.IsNullOrEmpty(device) &&
                    !string.Equals(device, _autoAnchorDevice, StringComparison.Ordinal))
                {
                    // Monitor distinto: forzar sondeo inmediato y invalidar
                    // cualquier sondeo en vuelo del monitor anterior.
                    lock (_pacingLock)
                    {
                        if (!_autoRefresh) return;
                        _autoAnchorDevice = device;
                        Interlocked.Increment(ref _pacingEpoch);
                        Interlocked.Exchange(ref _lastRefreshProbeTicks, 0);
                    }
                }
            }
            catch { }

            RefreshPacingFromDevice();
        }

        /// <summary>
        /// Monitor actual del HWND anclado (P/Invoke puro, seguro desde el
        /// hilo de render). Devuelve null si todavía no hay handle.
        /// </summary>
        private static string? ProbeAnchorDevice()
        {
            long hwnd = Interlocked.Read(ref _autoAnchorHwnd);
            if (hwnd == 0) return null;

            try
            {
                IntPtr window = new IntPtr(hwnd);
                // Un HWND destruido puede reutilizarse por otra ventana; sin
                // esta comprobación MonitorFromWindow caería en el primario.
                if (!IsWindow(window)) return null;

                IntPtr monitor = MonitorFromWindow(window, MonitorDefaultToNearest);
                if (monitor == IntPtr.Zero) return null;

                var info = new MonitorInfoEx { cbSize = (uint)Marshal.SizeOf<MonitorInfoEx>() };
                if (!GetMonitorInfo(monitor, ref info)) return null;
                return string.IsNullOrEmpty(info.szDevice) ? null : info.szDevice;
            }
            catch
            {
                return null;
            }
        }

        private const uint MonitorDefaultToNearest = 2;

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeRect { public int Left, Top, Right, Bottom; }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct MonitorInfoEx
        {
            public uint cbSize;
            public NativeRect rcMonitor;
            public NativeRect rcWork;
            public uint dwFlags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string szDevice;
        }

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

        [DllImport("user32.dll")]
        private static extern bool IsWindow(IntPtr hWnd);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MonitorInfoEx lpmi);

        /// <summary>
        /// Lanza el sondeo de pacing al thread pool como máximo una vez por
        /// intervalo. El bucle de render no debe pagar QueryDisplayConfig.
        /// </summary>
        private static void MaybeQueuePacingProbe()
        {
            long now = Stopwatch.GetTimestamp();
            if (now - Interlocked.Read(ref _lastRefreshProbeTicks) < RefreshProbeIntervalTicks) return;
            if (Interlocked.Exchange(ref _probeQueued, 1) != 0) return;

            ThreadPool.QueueUserWorkItem(static _ =>
            {
                try { RefreshPacingFromDevice(); }
                catch (Exception ex)
                {
                    // Una excepción sin capturar en el pool termina el proceso.
                    try { Trace.TraceError($"[AnimationManager] Pacing probe: {ex}"); } catch { }
                }
                finally { Volatile.Write(ref _probeQueued, 0); }
            });
        }

        /// <summary>
        /// Sondeo seguro desde cualquier hilo: solo P/Invoke, nunca toca
        /// controles. Se llama al registrar y cada 3 s dentro del bucle: así
        /// un cambio de modo del monitor o mover la ventana a otro monitor se
        /// corrige con una animación en curso (MonitorFromWindow + HWND
        /// guardado, sin acceder al Control desde el hilo de render).
        /// Si la detección falla se conserva el último refresco válido.
        /// </summary>
        private static void RefreshPacingFromDevice()
        {
            if (!_autoRefresh) return;

            long now = Stopwatch.GetTimestamp();
            if (now - Interlocked.Read(ref _lastRefreshProbeTicks) < RefreshProbeIntervalTicks) return;

            if (Interlocked.Exchange(ref _refreshProbeBusy, 1) != 0) return;
            int epoch = Volatile.Read(ref _pacingEpoch);
            try
            {
                Interlocked.Exchange(ref _lastRefreshProbeTicks, now);

                // Re-anclaje a mitad de animación: si la ventana cambió de
                // monitor, MonitorFromWindow (P/Invoke puro) lo delata y este
                // mismo sondeo ya usa el nombre nuevo.
                string? liveDevice = ProbeAnchorDevice();
                if (!string.IsNullOrEmpty(liveDevice) &&
                    !string.Equals(liveDevice, Volatile.Read(ref _autoAnchorDevice), StringComparison.Ordinal))
                {
                    lock (_pacingLock)
                    {
                        if (!_autoRefresh) return;
                        _autoAnchorDevice = liveDevice;
                    }
                }

                bool detected = RefreshRateDetector.TryDetectDeviceExact(
                    Volatile.Read(ref _autoAnchorDevice), out double hzExact);

                // Publicación atómica con la configuración: si Mode cambió
                // durante el P/Invoke, el resultado se descarta dentro del
                // lock (la comprobación y la escritura no dejan ventana).
                lock (_pacingLock)
                {
                    if (!_autoRefresh || epoch != _pacingEpoch)
                    {
                        // El sondeo caducó: permitir uno nuevo de inmediato
                        // para que reactivar AutoRefresh sea inmediato.
                        Interlocked.Exchange(ref _lastRefreshProbeTicks, 0);
                        return;
                    }

                    bool keepCurrent = !detected &&
                        Volatile.Read(ref _targetIntervalTicks) > 0;
                    if (keepCurrent) return;

                    long ticks = detected
                        ? (long)Math.Round(TimeSpan.TicksPerSecond / hzExact)
                        : TimeSpan.TicksPerSecond / 60; // respaldo si el target era 0
                    if (ticks <= 0) ticks = TimeSpan.TicksPerSecond / 60;

                    if (Volatile.Read(ref _targetIntervalTicks) != ticks)
                        Volatile.Write(ref _targetIntervalTicks, ticks);

                    Volatile.Write(ref _targetHzExact, detected ? hzExact : 60.0);
                }
            }
            finally
            {
                Volatile.Write(ref _refreshProbeBusy, 0);
            }
        }

        public static bool AdaptiveEnabled { get => _adaptiveEnabled; set => _adaptiveEnabled = value; }
        public static bool PauseWhenAllHidden { get => _pauseWhenAllHidden; set => _pauseWhenAllHidden = value; }
        public static void ConfigureThreadPriority(bool enable, ThreadPriority priority = ThreadPriority.AboveNormal) { _setThreadPriority = enable; _loopThreadPriority = priority; }
        public static void ConfigureAdaptive(double cpuThreshold, int lowFps = 30, int veryLowFps = 15) { _adaptiveCpuThreshold = Math.Max(0.0, Math.Min(1.0, cpuThreshold)); _adaptiveLowFps = Math.Max(1, lowFps); _adaptiveVeryLowFps = Math.Max(1, veryLowFps); }
        public static bool IsRunning => _isRunning;

        // FORCE FRAME (Cero Asignaciones de Memoria)
        // 🔥 FIX: Debounce de 4ms (Evita saturación de invalidaciones en ráfagas de clics)
        public static void ForceFrame()
        {
            long nowTicks = Stopwatch.GetTimestamp();

            // Si pasaron menos de 4ms desde el último ForceFrame, lo ignoramos.
            if (nowTicks - Interlocked.Read(ref _lastForceFrameTicks) < (Stopwatch.Frequency / 250)) // 4ms — más fluido con 1000 controles
                return;

            Interlocked.Exchange(ref _lastForceFrameTicks, nowTicks);
            Interlocked.Increment(ref _forcedFrames);

            try { _wakeEvent.Set(); } catch { }
        }

        public static void Start()
        {
            lock (_lifecycleLock)
            {
                if (_isRunning) return;

                SetTimePeriod();

                _isRunning = true;
                _wakeEvent.Reset();

                int generation = Interlocked.Increment(ref _renderGeneration);
                var thread = new Thread(() => LoopInternal(generation))
                {
                    IsBackground = true,
                    Name = "FluentWinForms_RenderThread"
                };

                if (_setThreadPriority)
                {
                    try { thread.Priority = _loopThreadPriority; } catch { }
                }

                _renderThread = thread;
                thread.Start();
            }
        }

        /// <summary>
        /// Detiene el hilo de render. Si quedan suscriptores (o entró uno
        /// durante el apagado) el motor se reactiva solo: para apagarlo de
        /// verdad usa <see cref="Shutdown"/> o desregistra los controles.
        /// </summary>
        public static void Stop()
        {
            Thread? thread;
            int stopGeneration;
            lock (_lifecycleLock)
            {
                // _isRunning sigue true durante el Join: un Start concurrente
                // no puede crear un segundo hilo sobre el que aún se apaga.
                if (!_isRunning || _stopping) return;
                _stopping = true;

                // Invalidar la generación antes de despertar: el hilo sale del
                // bucle y, si ya había uno nuevo, no toca su estado.
                stopGeneration = Interlocked.Increment(ref _renderGeneration);
                _wakeEvent.Set();
                thread = _renderThread;
            }

            // Join fuera del lock: un Stop desde el hilo de render no puede
            // esperarse a sí mismo.
            if (thread != null && thread != Thread.CurrentThread)
            {
                try { thread.Join(1000); } catch { }
            }

            lock (_lifecycleLock)
            {
                _renderThread = null;
                _isRunning = false;
                _stopping = false;
                if (Volatile.Read(ref _renderGeneration) == stopGeneration)
                    RestoreTimePeriod();
            }

            // Carrera Register/Unregister: si un suscriptor entró mientras se
            // apagaba, nadie más va a arrancar el motor; lo hacemos aquí.
            if (_activeSubs.Length > 0) Start();
        }

        private static void UpdateActiveSubsArray()
        {
            _activeSubs = _subsMaster.ToArray();
        }

        // 🔥 FIX PASO 3: Método Compact explícito y seguro para limpiar recolecciones muertas.
        private static void Compact()
        {
            lock (_lock)
            {
                bool changed = false;
                for (int i = _subsMaster.Count - 1; i >= 0; i--)
                {
                    if (!_subsMaster[i].TryGetTarget(out _))
                    {
                        _subsMaster.RemoveAt(i);
                        changed = true;
                    }
                }
                if (changed) UpdateActiveSubsArray();
            }
        }

        /// <summary>
        /// Recolección de seguridad al terminar una ráfaga de animación.
        /// No bloqueante y como máximo una vez cada <see cref="GcIdleFrameThreshold"/>
        /// frames: forzarla dentro del tick provocaba un GC completo (STW)
        /// cada ~3.6 s a 165 Hz, justo en mitad de la animación.
        /// </summary>
        private static void TryCollectGarbageOnIdle()
        {
            try
            {
                long frames = Interlocked.Read(ref _frames);
                if (frames - Interlocked.Read(ref _lastGcFrame) < GcIdleFrameThreshold) return;
                Interlocked.Exchange(ref _lastGcFrame, frames);
                GC.Collect(2, GCCollectionMode.Optimized, blocking: false, compacting: false);
            }
            catch { }
        }

        public static void Register(ModernControlBase c)
        {
            if (c == null) return;

            // El primer control que anima marca el ritmo del monitor donde vive.
            Control? anchor = c.FindForm();
            if (anchor == null && c.IsHandleCreated) anchor = c;
            RefreshPacing(anchor);

            lock (_lock)
            {
                // El HWND se guarda en el mismo lock que la suscripción: un
                // Unregister concurrente no puede borrarlo cuando ya hay un
                // control nuevo (la comprobación de "quedan suscriptores" y
                // el clear son atómicos respecto a este bloque).
                try
                {
                    if (anchor != null && !anchor.IsDisposed && anchor.IsHandleCreated)
                        Interlocked.Exchange(ref _autoAnchorHwnd, anchor.Handle.ToInt64());
                }
                catch { }

                bool known = false;
                for (int i = 0; i < _subsMaster.Count; i++)
                {
                    if (_subsMaster[i].TryGetTarget(out var t) && ReferenceEquals(t, c))
                    {
                        known = true;
                        break;
                    }
                }

                if (!known)
                {
                    _subsMaster.Add(new WeakReference<ModernControlBase>(c));
                    UpdateActiveSubsArray();
                }
            }

            // Start fuera del lock de suscriptores: su Join (en Stop) nunca
            // puede cruzarse con una lista bloqueada. Es idempotente y cubre
            // el caso de que el motor se haya apagado con el control vivo.
            Start();
        }

        public static void Unregister(ModernControlBase c)
        {
            if (c == null) return;

            bool stop;
            lock (_lock)
            {
                bool changed = false;
                for (int i = _subsMaster.Count - 1; i >= 0; i--)
                {
                    if (!_subsMaster[i].TryGetTarget(out var t) || ReferenceEquals(t, c))
                    {
                        _subsMaster.RemoveAt(i);
                        changed = true;
                    }
                }
                if (changed) UpdateActiveSubsArray();
                stop = _subsMaster.Count == 0;
                if (stop)
                {
                    // Atómico con Register: si otro control entró, este bloque
                    // no puede borrar el HWND que Register acaba de guardar.
                    Interlocked.Exchange(ref _autoAnchorHwnd, 0);
                }
            }

            // Stop (Join incluido) fuera del lock: el hilo de render puede
            // llamar aqui desde AnimationTick y no debe esperarse a si mismo.
            if (stop) Stop();
        }

        public static void Shutdown()
        {
            lock (_lock)
            {
                _subsMaster.Clear();
                UpdateActiveSubsArray();
                Interlocked.Exchange(ref _autoAnchorHwnd, 0);
            }
            Stop();
        }

        // ---------------------------------------------------------------------
        // DEDICATED RENDER LOOP (Cero Locks, Cero Allocations)
        // ---------------------------------------------------------------------
        private static void LoopInternal(int generation)
        {
            var sw = Stopwatch.StartNew();
            long lastTicks = sw.ElapsedTicks;
            _tickCounter = 0;

            try
            {
                while (generation == Volatile.Read(ref _renderGeneration))
                {
                    long nowTicks = sw.ElapsedTicks;
                    double dt = (nowTicks - lastTicks) * 1000.0 / Stopwatch.Frequency;
                    lastTicks = nowTicks;

                    // Lectura atómica de suscriptores sin bloquear la UI
                    var currentSubs = _activeSubs;

                    if (currentSubs.Length == 0)
                    {
                        // Solo el hilo vigente puede apagar el motor, y solo si
                        // de verdad no quedan suscriptores: entre el snapshot y
                        // este lock un Register pudo añadir uno. En ese caso se
                        // sigue vivo (nadie más arrancaría este hilo).
                        bool exit;
                        lock (_lifecycleLock)
                        {
                            exit = generation == Volatile.Read(ref _renderGeneration) &&
                                   _activeSubs.Length == 0;
                            if (exit)
                            {
                                _isRunning = false;
                                RestoreTimePeriod();
                            }
                        }
                        if (exit) return;

                        _wakeEvent.Wait(1);
                        _wakeEvent.Reset();
                        lastTicks = sw.ElapsedTicks;
                        continue;
                    }

                    if (_pauseWhenAllHidden)
                    {
                        bool anyVisible = false;
                        for (int i = 0; i < currentSubs.Length; i++)
                        {
                            try { if (currentSubs[i].TryGetTarget(out var c) && c.Visible && c.IsHandleCreated) { anyVisible = true; break; } } catch { }
                        }
                        if (!anyVisible)
                        {
                            _wakeEvent.Wait(250);
                            _wakeEvent.Reset();
                            if (generation != Volatile.Read(ref _renderGeneration)) break;
                            // No contar el tiempo dormido como frame: al
                            // reanudar el dt volvería a avanzar la animación
                            // de golpe (>250 ms).
                            lastTicks = sw.ElapsedTicks;
                            continue;
                        }
                    }

                    // Re-sondea el refresco del monitor anclado cada 3 s aunque
                    // haya una animación larga en curso (cambio de modo/VRR).
                    // El P/Invoke va a un hilo del pool: QDC puede bloquear y
                    // no debe robarle tiempo al frame.
                    if (_autoRefresh) MaybeQueuePacingProbe();

                    long targetTicks = Volatile.Read(ref _targetIntervalTicks);
                    TimeSpan effectiveTarget = targetTicks > 0
                        ? TimeSpan.FromTicks(targetTicks)
                        : TimeSpan.Zero;
                    if (_adaptiveEnabled && targetTicks > 0)
                    {
                        double cpuLoad = _metricsProvider?.GetCpuLoad() ?? 0.0;
                        bool onBattery = _metricsProvider?.IsOnBattery() ?? false;

                        if (onBattery && !_allowHighFpsOnBattery)
                        {
                            bool anyControlPrefersHigh = false;
                            for (int i = 0; i < currentSubs.Length; i++)
                            {
                                try { if (currentSubs[i].TryGetTarget(out var c) && c is IHighFpsPreference pref && pref.PreferHighFpsOnBattery) { anyControlPrefersHigh = true; break; } } catch { }
                            }
                            if (!anyControlPrefersHigh)
                            {
                                // Auto → _adaptiveLowFps; un Mode manual 60/120
                                // se respeta exacto (sin Math.Max que podría
                                // subirlo si lowFps fuese mayor). Unlocked
                                // explícito no entra aquí: el guard exige
                                // target > 0, igual que antes.
                                int configured = Volatile.Read(ref _configuredMode);
                                int hzCap = configured > 0 ? configured : _adaptiveLowFps;
                                effectiveTarget = TimeSpan.FromMilliseconds(1000.0 / hzCap);
                            }
                        }
                        else if (onBattery && _allowHighFpsOnBattery) { }
                        else
                        {
                            if (cpuLoad >= _adaptiveCpuThreshold)
                            {
                                effectiveTarget = TimeSpan.FromMilliseconds(1000.0 / _adaptiveLowFps);
                                if (cpuLoad > Math.Min(1.0, _adaptiveCpuThreshold + 0.15)) effectiveTarget = TimeSpan.FromMilliseconds(1000.0 / _adaptiveVeryLowFps);
                            }
                        }
                    }

                    // Notificar controles
                    for (int i = 0; i < currentSubs.Length; i++)
                    {
                        try { if (currentSubs[i].TryGetTarget(out var c)) c.AnimationTick((float)dt); } catch { }
                    }

                    // Solo métricas: la recolección forzada se movió al final
                    // de la ráfaga (ver TryCollectGarbageOnIdle). Un GC
                    // bloqueante cada 600 frames caía en plena animación.
                    Interlocked.Increment(ref _frames);

                    try { FrameTicked?.Invoke(dt); } catch { }
                    lock (_metricsLock)
                    {
                        _accDt += dt;
                        if (dt > _maxDt) _maxDt = dt;
                        _frameTimes[_frameTimeIndex] = dt;
                        _frameTimeIndex = (_frameTimeIndex + 1) % FrameHistorySize;
                    }

                    // Compactación asíncrona de referencias muertas
                    _tickCounter++;
                    if (_tickCounter >= CompactEveryTicks)
                    {
                        Task.Run(() => Compact());
                        _tickCounter = 0;
                    }

                    // 🔥 FIX PASO 3: Pacing Híbrido de Alta Precisión (Bajo consumo de CPU)
                    if (effectiveTarget > TimeSpan.Zero)
                    {
                        // effectiveTarget está en TimeSpan ticks (100 ns), pero
                        // sw.ElapsedTicks usa la frecuencia de QPC, que no
                        // siempre es 10 MHz: convertir evita un pacing
                        // escalado en hardware con otra frecuencia.
                        long frameTargetSwTicks =
                            (long)(effectiveTarget.TotalSeconds * Stopwatch.Frequency);
                        long elapsedForFrameSwTicks = sw.ElapsedTicks - nowTicks;
                        long waitSwTicks = frameTargetSwTicks - elapsedForFrameSwTicks;

                        if (waitSwTicks > 0)
                        {
                            // Si nos sobra más de 2ms, usamos el WaitEvent bloqueante (0% CPU)
                            if (waitSwTicks > Stopwatch.Frequency / 500)
                            {
                                int ms = (int)(waitSwTicks * 1000L / Stopwatch.Frequency) - 1;
                                if (ms > 0) _wakeEvent.Wait(ms);
                            }

                            // Tramo final: espera activa acotada. Un único
                            // Sleep(0) cedía el quantum entero y a 165/240 Hz
                            // podía sobrepasar el target hasta ~2 ms. Ahora se
                            // revalida el reloj y solo se hace spin en el
                            // último cuarto de milisegundo.
                            long remaining = frameTargetSwTicks - (sw.ElapsedTicks - nowTicks);
                            while (remaining > 0)
                            {
                                if (remaining > Stopwatch.Frequency / 4000)
                                    Thread.Sleep(0);
                                else
                                    Thread.SpinWait(50);

                                remaining = frameTargetSwTicks - (sw.ElapsedTicks - nowTicks);
                            }
                        }
                        else { Interlocked.Increment(ref _frameDrops); }

                        _wakeEvent.Reset();
                    }
                    else
                    {
                        _wakeEvent.Wait(1);
                        _wakeEvent.Reset();
                    }
                }
            }
            catch (Exception ex) { try { Trace.TraceError($"[AnimationManager] Loop error: {ex}"); } catch { } }
            finally
            {
                sw.Stop();
                bool current;
                lock (_lifecycleLock)
                {
                    current = generation == Volatile.Read(ref _renderGeneration);
                    if (current)
                    {
                        _isRunning = false;
                        RestoreTimePeriod();
                    }
                }
                if (current) TryCollectGarbageOnIdle();
            }
        }

        #region Diagnostics & Metrics API

        public static long Frames => Interlocked.Read(ref _frames);
        public static long ForcedFrames => Interlocked.Read(ref _forcedFrames);
        public static long FrameDrops => Interlocked.Read(ref _frameDrops);
        public static TimeSpan Uptime => _uptime.Elapsed;

        public static double AvgDtMs
        {
            get { lock (_metricsLock) { var f = Interlocked.Read(ref _frames); return f == 0 ? 0.0 : _accDt / f; } }
        }

        public static double MaxDtMs { get { lock (_metricsLock) { return _maxDt; } } }
        public static double P95FrameTimeMs => GetPercentile(0.95);
        public static double P99FrameTimeMs => GetPercentile(0.99);

        private static double GetPercentile(double percentile)
        {
            lock (_metricsLock)
            {
                int count = (int)Math.Min(_frames, FrameHistorySize);
                if (count == 0) return 0.0;
                double[] temp = System.Buffers.ArrayPool<double>.Shared.Rent(count);
                try { Array.Copy(_frameTimes, temp, count); Array.Sort(temp, 0, count); int index = (int)Math.Ceiling(percentile * count) - 1; return temp[Math.Max(0, index)]; }
                finally { System.Buffers.ArrayPool<double>.Shared.Return(temp, false); }
            }
        }

        public static int SubscriberCount => _activeSubs.Length;

        public static void ResetMetrics()
        {
            lock (_metricsLock)
            {
                _frames = 0; _accDt = 0; _frameDrops = 0; _maxDt = 0; _forcedFrames = 0;
                Interlocked.Exchange(ref _lastGcFrame, 0);
                Array.Clear(_frameTimes, 0, FrameHistorySize);
                _uptime.Restart();
            }
        }

        public static string DumpDiagnostics()
        {
            return $"AnimMgr Running={IsRunning} Mode={Mode} Hz={RefreshRateHz} HzExact={RefreshRateExactHz:0.###} Auto={_autoRefresh} Subs={SubscriberCount} Frames={Frames} " +
                   $"AvgDt={AvgDtMs:0.00}ms P95={P95FrameTimeMs:0.00}ms P99={P99FrameTimeMs:0.00}ms " +
                   $"MaxDt={MaxDtMs:0.00}ms Drops={FrameDrops} Forced={ForcedFrames} Uptime={Uptime.TotalSeconds:0}s";
        }

        #endregion
    }

    // -------------------------------------------------------------------------
    // SceneInvalidator (UI Thread Safe)
    // -------------------------------------------------------------------------
    public sealed class SceneInvalidator : IDisposable
    {
        private readonly Action _invalidateAction;
        private int _pending = 0;
        private bool _disposed = false;
        private readonly SynchronizationContext _syncContext;

        public SceneInvalidator(Action invalidateAction)
        {
            _invalidateAction = invalidateAction ?? throw new ArgumentNullException(nameof(invalidateAction));

            // 🔥 CANDADO ESTRUCTURAL: Falla inmediatamente si se intenta instanciar fuera del hilo de UI
            _syncContext = SynchronizationContext.Current
                ?? throw new InvalidOperationException("[SceneInvalidator] CRÍTICO: Debe ser instanciado desde el Hilo de la Interfaz de Usuario (UI Thread).");

            AnimationManager.FrameTicked += OnFrameTicked;
        }

        private void OnFrameTicked(double dt)
        {
            if (Interlocked.Exchange(ref _pending, 1) == 0)
            {
                // Ejecución 100% segura y garantizada en el Hilo de la UI
                _syncContext.Post(_ =>
                {
                    try { _invalidateAction(); }
                    catch (Exception ex) { Trace.TraceError($"[SceneInvalidator] Invoke error: {ex}"); } // 🔥 FIX PASO 6: Trazar excepciones en lugar de silenciarlas
                    finally { Interlocked.Exchange(ref _pending, 0); }
                }, null);
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            AnimationManager.FrameTicked -= OnFrameTicked;
            _disposed = true;
        }
    }

    // -------------------------------------------------------------------------
    // WindowsSystemMetricsProvider (Off-Thread Monitor)
    // -------------------------------------------------------------------------
    public sealed class WindowsSystemMetricsProvider : AnimationManager.ISystemMetricsProvider, IDisposable
    {
        private PerformanceCounter _cpuCounter;
        private bool _disposed = false;
        private double _cachedCpuLoad = 0.0;
        private bool _cachedBattery = false;
        private System.Threading.Timer _timer;

        public WindowsSystemMetricsProvider()
        {
            try { _cpuCounter = new PerformanceCounter("Processor", "% Processor Time", "_Total", readOnly: true); _ = _cpuCounter.NextValue(); } catch { _cpuCounter = null!; }
            _timer = new System.Threading.Timer(UpdateMetrics!, null, 1000, 1000);
        }

        private void UpdateMetrics(object state)
        {
            if (_disposed) return;

            // 🔥 FIX PASO 5: Normalización segura y probada (val ya es el total 0-100 en PerformanceCounter "_Total").
            try
            {
                if (_cpuCounter != null)
                {
                    float val = _cpuCounter.NextValue();
                    if (!float.IsNaN(val) && !float.IsInfinity(val))
                    {
                        _cachedCpuLoad = Math.Max(0.0, Math.Min(1.0, val / 100.0));
                    }
                }
            }
            catch { _cachedCpuLoad = 0.0; } // Fallback seguro

            try
            {
                SYSTEM_POWER_STATUS sps = new SYSTEM_POWER_STATUS();
                if (GetSystemPowerStatus(out sps))
                {
                    _cachedBattery = (sps.ACLineStatus == 0);
                }
                else
                {
                    _cachedBattery = false; // Fallback seguro
                }
            }
            catch { _cachedBattery = false; } // Fallback seguro
        }

        public double GetCpuLoad() => _cachedCpuLoad;
        public bool IsOnBattery() => _cachedBattery;

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _timer?.Dispose();
            try { _cpuCounter?.Dispose(); } catch { }
            _cpuCounter = null!;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct SYSTEM_POWER_STATUS { public byte ACLineStatus; public byte BatteryFlag; public byte BatteryLifePercent; public byte Reserved1; public int BatteryLifeTime; public int BatteryFullLifeTime; }

        [DllImport("kernel32.dll")]
        private static extern bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS lpSystemPowerStatus);
    }
}