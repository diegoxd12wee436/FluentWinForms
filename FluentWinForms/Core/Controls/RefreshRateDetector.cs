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
    }
}
