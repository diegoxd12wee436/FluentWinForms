#nullable enable
using System;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace FluentWinForms.Core
{
    /// <summary>
    /// Refresco real del monitor donde vive el control. El motor no debe
    /// asumir 60 Hz: en un panel de 120/144/165 Hz animar a 60 se nota, y
    /// animar "unlocked" quema CPU despertando cada milisegundo.
    /// Se consulta el modo actual del monitor (EnumDisplaySettings); el
    /// resultado se cachea en AnimationManager para no repetir el P/Invoke
    /// en cada ráfaga de animación.
    /// </summary>
    internal static class RefreshRateDetector
    {
        private const int EnumCurrentSettings = -1;
        private const int MinHz = 24;
        private const int MaxHz = 500;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct DevMode
        {
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmDeviceName;
            public ushort dmSpecVersion;
            public ushort dmDriverVersion;
            public ushort dmSize;
            public ushort dmDriverExtra;
            public uint dmFields;
            public int dmPositionX;
            public int dmPositionY;
            public uint dmDisplayOrientation;
            public uint dmDisplayFixedOutput;
            public short dmColor;
            public short dmDuplex;
            public short dmYResolution;
            public short dmTTOption;
            public short dmCollate;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmFormName;
            public ushort dmLogPixels;
            public uint dmBitsPerPel;
            public uint dmPelsWidth;
            public uint dmPelsHeight;
            public uint dmDisplayFlags;
            public uint dmDisplayFrequency;
            public uint dmICMMethod;
            public uint dmICMIntent;
            public uint dmMediaType;
            public uint dmDitherType;
            public uint dmReserved1;
            public uint dmReserved2;
            public uint dmPanningWidth;
            public uint dmPanningHeight;
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern bool EnumDisplaySettings(string? lpszDeviceName, int iModeNum, ref DevMode lpDevMode);

        /// <summary>
        /// Nombre GDI del monitor donde vive <paramref name="anchor"/>. Solo
        /// se llama desde el hilo UI (usa Screen/Control); el bucle de render
        /// reutiliza el nombre en <see cref="TryDetectDevice"/>.
        /// Sin ancla (o sin handle todavía) usa el monitor primario.
        /// </summary>
        internal static bool TryGetDeviceName(Control? anchor, out string? deviceName)
        {
            deviceName = null;
            try
            {
                Screen? screen = null;
                if (anchor != null && anchor.IsHandleCreated && !anchor.IsDisposed)
                    screen = Screen.FromControl(anchor);
                screen ??= Screen.PrimaryScreen;
                if (screen == null || string.IsNullOrEmpty(screen.DeviceName)) return false;

                deviceName = screen.DeviceName;
                return true;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Devuelve el refresco del monitor por nombre GDI. Solo P/Invoke, así
        /// que es seguro desde el hilo de render. Con null usa el dispositivo
        /// de la sesión (monitor primario).
        /// </summary>
        internal static bool TryDetectDevice(string? deviceName, out int hz)
        {
            hz = 0;
            try
            {
                var mode = new DevMode { dmSize = (ushort)Marshal.SizeOf<DevMode>() };
                if (!EnumDisplaySettings(string.IsNullOrEmpty(deviceName) ? null : deviceName,
                        EnumCurrentSettings, ref mode))
                    return false;

                uint detected = mode.dmDisplayFrequency;
                if (detected < MinHz || detected > MaxHz) return false;

                hz = (int)detected;
                return true;
            }
            catch
            {
                // Un fallo del P/Invoke no debe romper el motor: el llamador
                // conserva el último refresco válido (60 por defecto).
                return false;
            }
        }

        /// <summary>
        /// Atajo: resuelve el monitor del ancla y su refresco en una llamada
        /// (solo hilo UI).
        /// </summary>
        internal static bool TryDetect(Control? anchor, out int hz)
        {
            if (!TryGetDeviceName(anchor, out string? deviceName))
            {
                hz = 0;
                return false;
            }
            return TryDetectDevice(deviceName, out hz);
        }

        // ---------------------------------------------------------------------
        // Refresco fraccional (59.94 / 119.88): QueryDisplayConfig devuelve una
        // razón exacta; DEVMODE solo un entero. Si falla, se usa el entero.
        // ---------------------------------------------------------------------
        private const uint QdcOnlyActivePaths = 0x00000002;
        private const uint DisplayConfigDeviceInfoGetSourceName = 1;

        [StructLayout(LayoutKind.Sequential)]
        private struct Luid { public uint LowPart; public int HighPart; }

        [StructLayout(LayoutKind.Sequential)]
        private struct Ratio { public uint Numerator; public uint Denominator; }

        [StructLayout(LayoutKind.Sequential)]
        private struct PathSourceInfo
        {
            public Luid AdapterId;
            public uint Id;
            public uint ModeInfoIdx;
            public uint StatusFlags;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PathTargetInfo
        {
            public Luid AdapterId;
            public uint Id;
            public uint ModeInfoIdx;
            public uint OutputTechnology;
            public uint Rotation;
            public uint Scaling;
            public Ratio RefreshRate;
            public uint ScanLineOrdering;
            public int TargetAvailable;
            public uint StatusFlags;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PathInfo
        {
            public PathSourceInfo SourceInfo;
            public PathTargetInfo TargetInfo;
            public uint Flags;
        }

        // El API escribe 64 bytes por modo (union target/source/desktop).
        [StructLayout(LayoutKind.Sequential, Size = 64)]
        private struct ModeInfo
        {
            public uint InfoType;
            public uint Id;
            public Luid AdapterId;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct DeviceInfoHeader
        {
            public uint Type;
            public uint Size;
            public Luid AdapterId;
            public uint Id;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct SourceDeviceName
        {
            public DeviceInfoHeader Header;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string ViewGdiDeviceName;
        }

        [DllImport("user32.dll")]
        private static extern int GetDisplayConfigBufferSizes(
            uint flags, out uint numPathArrayElements, out uint numModeInfoArrayElements);

        [DllImport("user32.dll")]
        private static extern int QueryDisplayConfig(
            uint flags, ref uint numPathArrayElements, [Out] PathInfo[] pathInfoArray,
            ref uint numModeInfoArrayElements, [Out] ModeInfo[] modeInfoArray,
            IntPtr currentTopologyId);

        [DllImport("user32.dll")]
        private static extern int DisplayConfigGetDeviceInfo(ref SourceDeviceName deviceName);

        /// <summary>
        /// Refresco exacto (p. ej. 119.88). Prefiere QueryDisplayConfig y cae
        /// a <see cref="TryDetectDevice"/> si el API no está disponible.
        /// </summary>
        internal static bool TryDetectDeviceExact(string? deviceName, out double hz)
        {
            hz = 0;
            try
            {
                if (TryQueryExact(deviceName, out hz)) return true;
            }
            catch { }

            if (TryDetectDevice(deviceName, out int integer))
            {
                hz = integer;
                return true;
            }
            return false;
        }

        private static bool TryQueryExact(string? deviceName, out double hz)
        {
            hz = 0;
            if (GetDisplayConfigBufferSizes(QdcOnlyActivePaths, out uint pathCount, out uint modeCount) != 0)
                return false;
            if (pathCount == 0) return false;

            var paths = new PathInfo[pathCount];
            var modes = new ModeInfo[modeCount];
            if (QueryDisplayConfig(QdcOnlyActivePaths, ref pathCount, paths,
                    ref modeCount, modes, IntPtr.Zero) != 0)
                return false;

            double firstRate = 0;
            for (int i = 0; i < pathCount; i++)
            {
                ref PathInfo path = ref paths[i];
                if (path.TargetInfo.TargetAvailable == 0) continue;

                uint numerator = path.TargetInfo.RefreshRate.Numerator;
                uint denominator = path.TargetInfo.RefreshRate.Denominator;
                if (numerator == 0 || denominator == 0) continue;

                double rate = (double)numerator / denominator;
                if (rate < MinHz || rate > MaxHz) continue;

                if (firstRate == 0) firstRate = rate;

                if (string.IsNullOrEmpty(deviceName))
                {
                    hz = firstRate;
                    return true;
                }

                var name = new SourceDeviceName
                {
                    Header = new DeviceInfoHeader
                    {
                        Type = DisplayConfigDeviceInfoGetSourceName,
                        Size = (uint)Marshal.SizeOf<SourceDeviceName>(),
                        AdapterId = path.SourceInfo.AdapterId,
                        Id = path.SourceInfo.Id
                    },
                    ViewGdiDeviceName = string.Empty
                };

                if (DisplayConfigGetDeviceInfo(ref name) == 0 &&
                    string.Equals(name.ViewGdiDeviceName, deviceName, StringComparison.OrdinalIgnoreCase))
                {
                    hz = rate;
                    return true;
                }
            }

            return false;
        }
    }
}
