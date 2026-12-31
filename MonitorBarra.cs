// =====================================================================================
// MonitorBarra: widget de consumo del PC superpuesto a la barra de tareas de Windows 11,
// colocado justo a la izquierda del botón Inicio.
//
// Se compila con el csc.exe de .NET Framework 4.x (ver compilar.ps1), por eso usa C# 5:
// sin interpolación de cadenas, sin "?.", sin "out var".
//
// ORIGEN: este archivo lo escribió íntegramente un asistente de IA (Claude, en Claude Code)
// a partir de una petición de una frase. Se publica también como material formativo sobre
// desarrollo asistido por IA; el proceso completo está en docs/COMO-SE-HIZO-CON-IA.md.
//
// CÓMO LEERLO. Además de los comentarios normales hay dos etiquetas:
//
//   [LECCIÓN]     Una decisión que salió de medir o de corregir un error durante el
//                 desarrollo. Explica el porqué, no solo el qué.
//   [IA-REVISAR]  Un punto donde el código generado por IA merece la desconfianza de quien
//                 lo lea: depende de detalles no documentados de Windows, se escribió de
//                 memoria sin una fuente que lo respalde, o no se ha probado.
//
// MAPA DEL ARCHIVO (en este orden):
//   Native       Declaraciones P/Invoke de Win32, energía y NVML (GPU NVIDIA).
//   IUIAutomation…  Interop COM mínimo, escrito a mano, para localizar el botón Inicio.
//   Snapshot     Una lectura: valores de los sensores + geometría de la barra.
//   Sensors      Lee CPU, RAM, GPU y batería.
//   BarLocator   Encuentra la barra de tareas y la posición del botón Inicio.
//   Prefs        Qué indicadores ha ocultado el usuario desde el menú (en el registro).
//   Autostart    Entrada "Iniciar con Windows" del registro.
//   Palette, Column, Overlay   La interfaz (WPF construido por código, sin XAML).
//   App          Hilo de fondo que lee y ventana que pinta.
//   Program      Punto de entrada y modos de diagnóstico (--dump, --bench, --sin-pausa).
// =====================================================================================

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

// [LECCIÓN] Añadido en una revisión de seguridad hecha DESPUÉS de publicar el código. Windows
// busca las DLL que se piden solo por su nombre empezando por la carpeta del propio programa, y
// este se instala en una carpeta donde cualquier programa del usuario puede escribir. Un
// "nvml.dll" o un "powrprof.dll" falsos dejados ahí se habrían cargado en cada inicio de sesión.
// Con este atributo todas las DLL del archivo se buscan únicamente en System32.
// Consecuencia: con drivers de NVIDIA antiguos, que no instalan nvml.dll en System32, las
// columnas de GPU no aparecen.
[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]

namespace MonitorBarra
{
    // ---------------------------------------------------------------- Win32

    static class Native
    {
        [StructLayout(LayoutKind.Sequential)]
        public struct RECT { public int Left, Top, Right, Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        public struct MEMORYSTATUSEX
        {
            public uint dwLength, dwMemoryLoad;
            public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile,
                         ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual;
        }

        // [IA-REVISAR] La distribución de esta estructura se escribió de memoria. Un campo de
        // más o de menos no da error: da números absurdos. Solo se comprobó que los valores eran
        // verosímiles (porcentaje subiendo mientras cargaba, unos 30 W de carga); no se
        // contrastó con la cabecera oficial ni con otra herramienta.
        [StructLayout(LayoutKind.Sequential)]
        public struct SYSTEM_BATTERY_STATE
        {
            public byte AcOnLine, BatteryPresent, Charging, Discharging, Spare1, Spare2, Spare3, Tag;
            public uint MaxCapacity, RemainingCapacity;
            public int Rate; // mW; negativo al descargar
            public uint EstimatedTime, DefaultAlert1, DefaultAlert2;
        }

        public const int GWL_EXSTYLE = -20;
        public const long WS_EX_TOOLWINDOW = 0x80, WS_EX_NOACTIVATE = 0x08000000;

        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindow(string cls, string title);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string title);
        [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
        [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr h);
        [DllImport("user32.dll")] public static extern uint GetDpiForWindow(IntPtr h);
        [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
        [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] public static extern IntPtr GetWindowLongPtr(IntPtr h, int idx);
        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] public static extern IntPtr SetWindowLongPtr(IntPtr h, int idx, IntPtr v);
        [DllImport("user32.dll")] public static extern IntPtr GetWindow(IntPtr h, uint cmd);
        [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr h);
        [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int cmd);
        [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);

        [DllImport("kernel32.dll")] public static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX m);
        [DllImport("kernel32.dll")] public static extern bool GetSystemTimes(out long idle, out long kernel, out long user);

        [DllImport("powrprof.dll")] public static extern uint CallNtPowerInformation(int level, IntPtr inBuf, uint inLen, out SYSTEM_BATTERY_STATE state, uint outLen);
        [DllImport("shell32.dll")] public static extern int SHQueryUserNotificationState(out int state);

        // NVML: la librería de telemetría que instala el driver de NVIDIA (la misma que usa nvidia-smi).
        // La alternativa obvia, lanzar nvidia-smi cada segundo y leer su salida, crea un proceso
        // por lectura; llamar a la librería lo evita.
        // [IA-REVISAR] Uso, temperatura y vatios coincidieron con nvidia-smi. La VRAM no: el
        // widget marcaba unos 0,17 GB más (0,23 GB frente a 59 MiB). Probablemente esta función
        // cuenta la memoria que reserva el driver y nvidia-smi no, pero no se ha confirmado.
        [StructLayout(LayoutKind.Sequential)] public struct NvUtil { public uint Gpu, Memory; }
        [StructLayout(LayoutKind.Sequential)] public struct NvMem { public ulong Total, Free, Used; }
        [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)] public static extern int nvmlInit_v2();
        [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)] public static extern int nvmlDeviceGetHandleByIndex_v2(uint index, out IntPtr device);
        [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Ansi)] public static extern int nvmlDeviceGetName(IntPtr device, StringBuilder name, uint length);
        [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)] public static extern int nvmlDeviceGetUtilizationRates(IntPtr device, out NvUtil util);
        [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)] public static extern int nvmlDeviceGetMemoryInfo(IntPtr device, out NvMem mem);
        [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)] public static extern int nvmlDeviceGetTemperature(IntPtr device, int sensor, out uint temp);
        [DllImport("nvml.dll", CallingConvention = CallingConvention.Cdecl)] public static extern int nvmlDeviceGetPowerUsage(IntPtr device, out uint milliwatts);
    }

    // ---------------------------------------------------------------- UI Automation (COM)
    // Declaración mínima de la API nativa de UI Automation: solo los métodos que se usan,
    // con huecos (_n) para respetar el orden de la tabla virtual.
    //
    // [LECCIÓN] Este cambio nació de una hipótesis equivocada. La primera versión usaba
    // System.Windows.Automation (la envoltura administrada) y gastaba demasiada CPU; el
    // asistente culpó a la envoltura y la sustituyó por estas declaraciones. El consumo apenas
    // bajó: los culpables eran otros dos (ver Sensors.ReadCpu y BarLocator). El cambio se
    // quedó porque quita dos dependencias (la memoria bajó de 107 a 80 MB, pero en esa
    // medición también se habían quitado los contadores PDH, así que no se sabe cuánto es
    // mérito suyo). A cambio introdujo el punto más frágil del archivo.
    //
    // [IA-REVISAR] En COM se llama a los métodos por su
    // posición en la tabla virtual, no por su nombre: si falta o sobra un hueco se ejecuta
    // OTRO método con los argumentos equivocados, y lo normal es que el proceso se cierre sin
    // más. El orden y los identificadores (GUID) se escribieron de memoria. La única
    // comprobación fue que devuelven las mismas coordenadas que la envoltura administrada
    // había dado antes (Inicio en x=490, Widgets hasta x=68). Antes de añadir métodos,
    // contrástalo con UIAutomationClient.h del SDK de Windows.

    [ComImport, Guid("ff48dba4-60ef-4201-aa87-54103eef594e")]
    class CUIAutomation { }

    [ComImport, Guid("352ffba8-0973-437c-a61f-f64cafd81df9"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IUIAutomationCondition { }

    [ComImport, Guid("30cbe57d-d9d0-452a-ab13-7ac5ac4825ee"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IUIAutomation
    {
        void _1(); void _2(); void _3();
        [PreserveSig] int ElementFromHandle(IntPtr hwnd, out IUIAutomationElement element);
        void _5(); void _6(); void _7(); void _8(); void _9(); void _10(); void _11(); void _12();
        void _13(); void _14(); void _15(); void _16(); void _17(); void _18(); void _19(); void _20();
        [PreserveSig] int CreatePropertyCondition(int propertyId, object value, out IUIAutomationCondition condition);
    }

    [ComImport, Guid("d22108aa-8ac5-49a5-837b-37bbb3d7591e"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IUIAutomationElement
    {
        void _1(); void _2();
        [PreserveSig] int FindFirst(int scope, IUIAutomationCondition condition, out IUIAutomationElement found);
        void _4(); void _5(); void _6(); void _7();
        [PreserveSig] int GetCurrentPropertyValue(int propertyId, out object value);
    }

    // ---------------------------------------------------------------- Datos

    /// <summary>Una lectura completa: sensores + geometría de la barra. Se crea en el hilo de fondo.</summary>
    sealed class Snapshot
    {
        public double Cpu = double.NaN, RamPct = double.NaN, RamUsedGb, RamTotalGb;
        public bool HasGpu;
        public string GpuName = "";
        public double Gpu = double.NaN, VramUsedGb = double.NaN, VramTotalGb, GpuTemp = double.NaN, GpuW = double.NaN;
        public bool HasBattery, OnBattery, Charging;
        public int BatPct;
        public double BatW = double.NaN;

        public IntPtr Taskbar;
        public Native.RECT Bar;
        public double Scale = 1;
        public int StartLeft = -1, LeftLimit, TrayLeft = -1;
        public bool Light, Fullscreen;
    }

    sealed class Sensors
    {
        bool nvmlOk, havePrev;
        long prevIdle, prevKernel, prevUser;
        IntPtr gpu;
        string gpuName = "";

        public Sensors()
        {
            try
            {
                if (Native.nvmlInit_v2() == 0 && Native.nvmlDeviceGetHandleByIndex_v2(0, out gpu) == 0)
                {
                    nvmlOk = true;
                    StringBuilder sb = new StringBuilder(96);
                    if (Native.nvmlDeviceGetName(gpu, sb, 96) == 0)
                        gpuName = sb.ToString().Replace("NVIDIA ", "").Replace("GeForce ", "");
                }
            }
            catch { nvmlOk = false; } // sin driver NVIDIA: se ocultan las columnas de GPU
        }

        public void Fill(Snapshot s)
        {
            s.Cpu = ReadCpu();

            Native.MEMORYSTATUSEX m = new Native.MEMORYSTATUSEX();
            m.dwLength = (uint)Marshal.SizeOf(typeof(Native.MEMORYSTATUSEX));
            if (Native.GlobalMemoryStatusEx(ref m) && m.ullTotalPhys > 0)
            {
                const double GB = 1024.0 * 1024 * 1024;
                s.RamTotalGb = m.ullTotalPhys / GB;
                s.RamUsedGb = (m.ullTotalPhys - m.ullAvailPhys) / GB;
                s.RamPct = 100.0 * s.RamUsedGb / s.RamTotalGb;
            }

            if (nvmlOk)
            {
                try
                {
                    s.HasGpu = true;
                    s.GpuName = gpuName;
                    Native.NvUtil u; Native.NvMem mem; uint t, mw;
                    if (Native.nvmlDeviceGetUtilizationRates(gpu, out u) == 0) s.Gpu = u.Gpu;
                    if (Native.nvmlDeviceGetMemoryInfo(gpu, out mem) == 0 && mem.Total > 0)
                    {
                        const double GB = 1024.0 * 1024 * 1024;
                        s.VramUsedGb = mem.Used / GB;
                        s.VramTotalGb = mem.Total / GB;
                    }
                    if (Native.nvmlDeviceGetTemperature(gpu, 0, out t) == 0) s.GpuTemp = t;
                    if (Native.nvmlDeviceGetPowerUsage(gpu, out mw) == 0) s.GpuW = mw / 1000.0;
                }
                catch { s.HasGpu = false; }
            }

            try
            {
                Native.SYSTEM_BATTERY_STATE b;
                uint size = (uint)Marshal.SizeOf(typeof(Native.SYSTEM_BATTERY_STATE));
                if (Native.CallNtPowerInformation(5 /* SystemBatteryState */, IntPtr.Zero, 0, out b, size) == 0 && b.BatteryPresent != 0)
                {
                    s.HasBattery = true;
                    s.OnBattery = b.AcOnLine == 0;
                    s.Charging = b.Charging != 0;
                    if (b.MaxCapacity > 0) s.BatPct = (int)Math.Round(100.0 * b.RemainingCapacity / b.MaxCapacity);
                    if (b.Rate != int.MinValue && b.Rate != 0) s.BatW = Math.Abs(b.Rate) / 1000.0;
                }
            }
            catch { }
        }

        double ReadCpu()
        {
            // Porcentaje de tiempo de CPU ocupado desde la lectura anterior.
            //
            // [LECCIÓN] La primera versión leía el contador de rendimiento "% Processor Utility",
            // que es el dato exacto del Administrador de tareas. En el equipo de pruebas, solo
            // inicializar esos contadores (PDH) costó 9,6 s de reloj y 16,7 s de CPU. Se cambió
            // precisión por coste: este valor se basa en tiempo de CPU y puede salir algo más
            // bajo que el del Administrador de tareas, pero es instantáneo.
            long idle, kernel, user;
            if (!Native.GetSystemTimes(out idle, out kernel, out user)) return double.NaN;
            double result = double.NaN;
            if (havePrev)
            {
                long total = (kernel - prevKernel) + (user - prevUser);
                if (total > 0) result = 100.0 * (total - (idle - prevIdle)) / total;
            }
            prevIdle = idle; prevKernel = kernel; prevUser = user; havePrev = true;
            return result;
        }
    }

    /// <summary>Localiza la barra de tareas y, dentro de ella, el botón Inicio (vía UI Automation).</summary>
    sealed class BarLocator
    {
        const int AutomationIdProperty = 30011, BoundingRectangleProperty = 30001, ScopeDescendants = 4;

        IntPtr bar;
        IUIAutomation uia;
        IUIAutomationCondition isStart, isWidgets;
        // [LECCIÓN] Buscar un botón dentro de la barra cuesta cientos de ms (entre 185 y 541 en
        // las pruebas); releer la posición de uno ya localizado, unos 3 ms. La versión que
        // buscaba en cada lectura gastaba un 14 % de un núcleo. Por eso se guardan los elementos
        // y solo se vuelve a buscar si se pierden.
        IUIAutomationElement startEl, widgetsEl;
        int sinceSearch = int.MaxValue / 2;

        public void Fill(Snapshot s)
        {
            if (bar == IntPtr.Zero || !Native.IsWindow(bar))
            {
                bar = Native.FindWindow("Shell_TrayWnd", null);
                Release(ref startEl);
                Release(ref widgetsEl);
                sinceSearch = int.MaxValue / 2;
            }
            s.Taskbar = bar;
            if (bar == IntPtr.Zero) return;

            Native.GetWindowRect(bar, out s.Bar);
            uint dpi = Native.GetDpiForWindow(bar);
            s.Scale = dpi > 0 ? dpi / 96.0 : 1.0;

            int startLeft = -1, widgetsRight = -1;
            try { Query(out startLeft, out widgetsRight); } catch { }
            s.StartLeft = startLeft;
            s.LeftLimit = (widgetsRight > 0 && widgetsRight <= startLeft) ? widgetsRight : s.Bar.Left;

            IntPtr tray = Native.FindWindowEx(bar, IntPtr.Zero, "TrayNotifyWnd", null);
            Native.RECT tr;
            if (tray != IntPtr.Zero && Native.GetWindowRect(tray, out tr) && tr.Right > tr.Left) s.TrayLeft = tr.Left;
        }

        void Query(out int startLeft, out int widgetsRight)
        {
            startLeft = -1; widgetsRight = -1;
            if (uia == null)
            {
                // [IA-REVISAR] "StartButton" y "WidgetsButton" son identificadores internos de la
                // barra de Windows 11. No están documentados: se obtuvieron inspeccionando la barra
                // del equipo de pruebas (build 26300) y Microsoft puede cambiarlos cuando quiera.
                uia = (IUIAutomation)new CUIAutomation();
                uia.CreatePropertyCondition(AutomationIdProperty, "StartButton", out isStart);
                uia.CreatePropertyCondition(AutomationIdProperty, "WidgetsButton", out isWidgets);
            }

            double[] rs = RectOf(ref startEl), rw = RectOf(ref widgetsEl);

            // Búsqueda lenta: como mucho cada 10 s si falta Inicio, o cada 60 s si solo falta Widgets
            // (puede estar desactivado en la configuración de la barra).
            sinceSearch++;
            if ((startEl == null && sinceSearch >= 10) || (widgetsEl == null && sinceSearch >= 60))
            {
                sinceSearch = 0;
                IUIAutomationElement root;
                if (uia.ElementFromHandle(bar, out root) == 0 && root != null)
                {
                    try
                    {
                        if (startEl == null && isStart != null) { root.FindFirst(ScopeDescendants, isStart, out startEl); rs = RectOf(ref startEl); }
                        if (widgetsEl == null && isWidgets != null) { root.FindFirst(ScopeDescendants, isWidgets, out widgetsEl); rw = RectOf(ref widgetsEl); }
                    }
                    finally { Marshal.ReleaseComObject(root); }
                }
            }

            if (rs != null) startLeft = (int)rs[0];
            if (rw != null) widgetsRight = (int)(rw[0] + rw[2]);
        }

        /// <returns>{izquierda, arriba, ancho, alto} en píxeles de pantalla; si el elemento ya no
        /// es válido lo libera y devuelve null.</returns>
        static double[] RectOf(ref IUIAutomationElement e)
        {
            if (e == null) return null;
            try
            {
                object v;
                if (e.GetCurrentPropertyValue(BoundingRectangleProperty, out v) == 0)
                {
                    double[] r = v as double[];
                    if (r != null && r.Length == 4 && r[2] > 0) return r;
                }
            }
            catch { }
            Release(ref e);
            return null;
        }

        static void Release(ref IUIAutomationElement e)
        {
            if (e == null) return;
            try { Marshal.ReleaseComObject(e); } catch { }
            e = null;
        }
    }

    /// <summary>Indicadores que el usuario ha ocultado; se guardan en el registro de su usuario.</summary>
    static class Prefs
    {
        const string Key = @"Software\MonitorBarra", Value = "Ocultos";

        public static HashSet<string> LoadHidden()
        {
            HashSet<string> hidden = new HashSet<string>();
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(Key))
                {
                    string v = k == null ? null : k.GetValue(Value) as string;
                    if (v != null) foreach (string n in v.Split(',')) if (n.Length > 0) hidden.Add(n);
                }
            }
            catch { }
            return hidden;
        }

        public static void SaveHidden(HashSet<string> hidden)
        {
            try { using (RegistryKey k = Registry.CurrentUser.CreateSubKey(Key)) k.SetValue(Value, string.Join(",", hidden)); }
            catch { }
        }
    }

    static class Autostart
    {
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run", Name = "MonitorBarra";

        public static bool IsEnabled()
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKey))
                    return k != null && k.GetValue(Name) != null;
            }
            catch { return false; }
        }

        public static void Set(bool on)
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.CreateSubKey(RunKey))
                {
                    if (on) k.SetValue(Name, "\"" + Assembly.GetExecutingAssembly().Location + "\"");
                    else k.DeleteValue(Name, false);
                }
            }
            catch { }
        }
    }

    // ---------------------------------------------------------------- Interfaz

    sealed class Palette
    {
        public Brush Text, Track, Normal, Warn, Crit;
        // Fondo y borde del panel que agrupa los indicadores. Es más claro que la barra de tareas
        // y de tono azulado, para distinguirlo del panel blanco del widget hermano MonitorIA.
        public Brush Group, Edge;
        // Resaltado de la columna que tiene el ratón encima.
        public Brush Hover;

        public static Palette For(bool light)
        {
            Palette p = new Palette();
            if (light)
            {
                p.Text = B(0xFF, 0x1B, 0x1B, 0x1B); p.Track = B(0x26, 0x00, 0x00, 0x00);
                p.Group = B(0xE6, 0xE8, 0xF2, 0xFF); p.Edge = B(0x59, 0x00, 0x5F, 0xB8); p.Hover = B(0x12, 0x00, 0x00, 0x00);
                p.Normal = B(0xFF, 0x00, 0x5F, 0xB8); p.Warn = B(0xFF, 0xB3, 0x6B, 0x00); p.Crit = B(0xFF, 0xC4, 0x2B, 0x1C);
            }
            else
            {
                p.Text = B(0xFF, 0xFF, 0xFF, 0xFF); p.Track = B(0x30, 0xFF, 0xFF, 0xFF);
                p.Group = B(0x30, 0x60, 0xCD, 0xFF); p.Edge = B(0x66, 0x60, 0xCD, 0xFF); p.Hover = B(0x16, 0xFF, 0xFF, 0xFF);
                p.Normal = B(0xFF, 0x60, 0xCD, 0xFF); p.Warn = B(0xFF, 0xFF, 0xC8, 0x3D); p.Crit = B(0xFF, 0xFF, 0x7B, 0x72);
            }
            return p;
        }

        static Brush B(byte a, byte r, byte g, byte b)
        {
            SolidColorBrush br = new SolidColorBrush(Color.FromArgb(a, r, g, b));
            br.Freeze();
            return br;
        }
    }

    /// <summary>Una métrica: etiqueta, valor, barrita de nivel y su propio aviso emergente.</summary>
    // [LECCIÓN] La estructura y las medidas de esta clase son, a propósito, las mismas que las de la
    // columna del widget hermano MonitorIA. Con medidas "equivalentes" pero una estructura distinta
    // (aquí se centraba el contenido directamente; allí, dentro de un borde con margen), el
    // redondeo a píxeles dejaba el texto de un widget un píxel por debajo del otro. Se vio al
    // medir una captura fila a fila; a simple vista parecían alineados.
    sealed class Column
    {
        public const double Width = 50, BarWidth = 30;
        // Alfa 1/255: invisible, pero hace que toda la columna reciba el ratón.
        static readonly Brush Clear = new SolidColorBrush(Color.FromArgb(1, 128, 128, 128));
        static readonly FontFamily Font = new FontFamily("Segoe UI Variable Text, Segoe UI");

        public readonly Border Root;
        // El texto de la etiqueta hace también de identificador en las preferencias guardadas:
        // si se cambia, ese indicador vuelve a mostrarse a quien lo tuviera oculto.
        public readonly string Name;
        public bool Active = true;
        public readonly ToolTip Tip;
        readonly TextBlock label, value, title;
        readonly Grid rows = new Grid();
        readonly List<TextBlock> rowName = new List<TextBlock>(), rowValue = new List<TextBlock>();
        readonly Border track, fill;
        Palette palette = Palette.For(true);
        bool hover;
        int level;

        public Column(string name)
        {
            Name = name;
            label = new TextBlock { Text = name, FontFamily = Font, FontSize = 9, Opacity = 0.66, HorizontalAlignment = HorizontalAlignment.Center };
            value = new TextBlock { Text = "–", FontFamily = Font, FontSize = 13, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, -1, 0, 0) };
            fill = new Border { Height = 3, Width = 0, CornerRadius = new CornerRadius(1.5), HorizontalAlignment = HorizontalAlignment.Left };
            track = new Border { Height = 3, Width = BarWidth, CornerRadius = new CornerRadius(1.5), Margin = new Thickness(0, 2, 0, 0), Child = fill };
            StackPanel stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            stack.Children.Add(label);
            stack.Children.Add(value);
            stack.Children.Add(track);

            // Aviso emergente: un título y una tabla de dos columnas (concepto, valor).
            title = new TextBlock { FontFamily = Font, FontSize = 12, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 4) };
            rows.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            rows.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            StackPanel tip = new StackPanel { Margin = new Thickness(4) };
            tip.Children.Add(title);
            tip.Children.Add(rows);
            Tip = new ToolTip { Content = tip, Placement = PlacementMode.Top, VerticalOffset = -6 };

            Root = new Border { Width = Width, CornerRadius = new CornerRadius(4), Margin = new Thickness(0, 1, 0, 1), Child = stack, Background = Clear, Cursor = Cursors.Hand, ToolTip = Tip };
            ToolTipService.SetInitialShowDelay(Root, 350);
            ToolTipService.SetShowDuration(Root, 60000);
            Root.MouseEnter += delegate { hover = true; Paint(palette); };
            Root.MouseLeave += delegate { hover = false; Paint(palette); };
        }

        /// <param name="lvl">0 normal, 1 aviso, 2 crítico</param>
        public void Set(string text, double fraction, int lvl, Palette p)
        {
            value.Text = text;
            level = lvl;
            if (double.IsNaN(fraction)) fraction = 0;
            fill.Width = Math.Round(BarWidth * Math.Max(0, Math.Min(1, fraction)));
            Paint(p);
        }

        /// <summary>Contenido del aviso emergente.</summary>
        /// <param name="pairs">Filas como pares concepto, valor: "En uso", "11,2 GB", "Libre", "4,2 GB"…</param>
        public void SetTip(string head, params string[] pairs)
        {
            title.Text = head;
            int n = pairs.Length / 2;
            while (rowName.Count < n)
            {
                int r = rowName.Count;
                rows.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                TextBlock a = new TextBlock { FontFamily = Font, FontSize = 12, Margin = new Thickness(0, 1, 0, 1) };
                TextBlock b = new TextBlock { FontFamily = Font, FontSize = 12, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(16, 1, 0, 1) };
                Grid.SetRow(a, r); Grid.SetColumn(a, 0);
                Grid.SetRow(b, r); Grid.SetColumn(b, 1);
                rows.Children.Add(a);
                rows.Children.Add(b);
                rowName.Add(a);
                rowValue.Add(b);
            }
            for (int r = 0; r < rowName.Count; r++)
            {
                Visibility v = r < n ? Visibility.Visible : Visibility.Collapsed;
                rowName[r].Visibility = rowValue[r].Visibility = v;
                if (r < n) { rowName[r].Text = pairs[2 * r]; rowValue[r].Text = pairs[2 * r + 1]; }
            }
        }

        public void Paint(Palette p)
        {
            palette = p;
            Root.Background = hover ? p.Hover : Clear;
            label.Foreground = p.Text;
            value.Foreground = level == 2 ? p.Crit : (level == 1 ? p.Warn : p.Text);
            track.Background = p.Track;
            fill.Background = level == 2 ? p.Crit : (level == 1 ? p.Warn : p.Normal);
        }
    }

    sealed class Overlay : Window
    {
        public readonly IntPtr OwnerHandle;
        const double Gap = 6, Pad = 5; // Pad: borde (1) + margen interior (4) del panel, a cada lado

        readonly Border root;
        readonly Column cCpu = new Column("CPU"), cRam = new Column("RAM"), cGpu = new Column("GPU"),
                        cVram = new Column("VRAM"), cTemp = new Column("TEMP"), cW = new Column("GPU W"), cBat = new Column("BAT W");
        readonly Column[] cols;
        readonly HashSet<string> hidden = Prefs.LoadHidden();
        readonly List<MenuItem> picks = new List<MenuItem>();
        Snapshot last;
        Palette palette = Palette.For(true);
        bool light = true;
        IntPtr hwnd;

        public Overlay(IntPtr taskbar)
        {
            OwnerHandle = taskbar;
            Title = "MonitorBarra";
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            ShowActivated = false;
            Focusable = false;
            Topmost = true;
            UseLayoutRounding = true;
            SnapsToDevicePixels = true;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = -10000; Top = -10000; Width = Column.Width; Height = 40;

            // Al ser "propiedad" (owned window) de la barra de tareas, Windows la mantiene siempre
            // encima de ella. La alternativa habitual, reafirmar "siempre visible" con un
            // temporizador, parpadea cada vez que se pulsa la barra.
            //
            // Esa regla tiene una excepción que obligó a añadir StayAboveTaskbar (más abajo).
            //
            // [IA-REVISAR] El diseño da por hecho que Windows retira la ventana junto con la barra
            // cuando una aplicación pasa a pantalla completa; eso no se ha comprobado. La segunda
            // vía, ocultarla cuando Program.UserState() avisa, se vio funcionar una vez (con la capa
            // de control de pantalla del asistente, que ocupa toda la pantalla), pero no con un
            // vídeo ni con un juego.
            new WindowInteropHelper(this).Owner = taskbar;

            cols = new Column[] { cCpu, cRam, cGpu, cVram, cTemp, cW, cBat };
            StackPanel row = new StackPanel { Orientation = Orientation.Horizontal };
            foreach (Column c in cols) row.Children.Add(c.Root);

            // El panel: mismas medidas que el de MonitorIA para que los dos grupos queden alineados.
            root = new Border { CornerRadius = new CornerRadius(7), BorderThickness = new Thickness(1), Padding = new Thickness(Pad - 1, 0, Pad - 1, 0), Margin = new Thickness(0, 4, 0, 4), Child = row };
            Content = root;

            root.MouseLeftButtonUp += delegate { OpenTaskManager(); };
            // Con el foco en la ventana el menú se cierra solo al hacer clic fuera.
            root.PreviewMouseRightButtonDown += delegate { if (hwnd != IntPtr.Zero) Native.SetForegroundWindow(hwnd); };
            root.ContextMenu = BuildMenu();

            SourceInitialized += delegate
            {
                hwnd = new WindowInteropHelper(this).Handle;
                long ex = Native.GetWindowLongPtr(hwnd, Native.GWL_EXSTYLE).ToInt64();
                Native.SetWindowLongPtr(hwnd, Native.GWL_EXSTYLE, new IntPtr(ex | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE));
            };

            PaintRoot();
            foreach (Column c in cols) c.Paint(palette);
        }

        /// <summary>Una casilla por indicador. El menú no se cierra al pulsarlas, para cambiar varias seguidas.</summary>
        void AddPicks(ContextMenu menu)
        {
            menu.Items.Add(new MenuItem { Header = "Indicadores visibles", IsEnabled = false });
            foreach (Column c in cols)
            {
                Column col = c;
                MenuItem m = new MenuItem { Header = col == cBat ? "BAT W (solo con batería)" : col.Name, IsCheckable = true, IsChecked = !hidden.Contains(col.Name), StaysOpenOnClick = true, Tag = col };
                m.Click += delegate
                {
                    if (m.IsChecked) hidden.Remove(col.Name); else hidden.Add(col.Name);
                    Prefs.SaveHidden(hidden);
                    LockLastPick();
                    if (last != null) Place(last);
                };
                picks.Add(m);
                menu.Items.Add(m);
            }
            LockLastPick();
        }

        /// <summary>La última casilla marcada no se puede quitar: sin indicadores no quedaría dónde
        /// hacer clic para recuperarlos. BAT W no cuenta, porque solo aparece con batería.</summary>
        void LockLastPick()
        {
            int n = 0;
            foreach (MenuItem m in picks) if (m.IsChecked && m.Tag != cBat) n++;
            foreach (MenuItem m in picks) m.IsEnabled = !(m.IsChecked && n == 1 && m.Tag != cBat);
        }

        // [LECCIÓN] El menú estuvo una semana publicado sin que nadie hiciera clic derecho. La
        // primera prueba con ratón real confirmó que abre, que las casillas funcionan, que la
        // elección se guarda y sobrevive a un reinicio, y que se cierra con Escape o con un clic
        // fuera. Además destapó dos fallos que ninguna
        // lectura del código había visto, los dos con la misma causa: al abrir el menú, la barra de
        // tareas pasaba por delante del widget y tapaba también el final del menú (ver
        // StayAboveTaskbar).
        //
        // [IA-REVISAR] Siguen sin probarse el clic izquierdo, el aviso emergente y las opciones
        // "Iniciar con Windows" y "Cerrar el widget" del menú.
        ContextMenu BuildMenu()
        {
            // El menú se abre junto al ratón, 6 px más arriba, y se dibuja por encima de la barra
            // de tareas (tapa parte del widget mientras está abierto). Anclarlo por encima del
            // panel con ContextMenuService quedaría más limpio, pero esa variante no se pudo
            // probar con ratón real, así que se deja la que sí se comprobó.
            ContextMenu menu = new ContextMenu { Placement = PlacementMode.Top, VerticalOffset = -6 };
            AddPicks(menu);
            menu.Items.Add(new Separator());
            MenuItem task = new MenuItem { Header = "Abrir el Administrador de tareas" };
            task.Click += delegate { OpenTaskManager(); };
            MenuItem auto = new MenuItem { Header = "Iniciar con Windows", IsCheckable = true };
            auto.Click += delegate { Autostart.Set(auto.IsChecked); };
            MenuItem quit = new MenuItem { Header = "Cerrar el widget" };
            quit.Click += delegate { Application.Current.Shutdown(); };
            menu.Items.Add(task);
            menu.Items.Add(auto);
            menu.Items.Add(new Separator());
            menu.Items.Add(quit);
            menu.Opened += delegate { auto.IsChecked = Autostart.IsEnabled(); };
            return menu;
        }

        static void OpenTaskManager()
        {
            // Ruta completa: por el nombre a secas, Windows podría ejecutar otro "taskmgr.exe"
            // que estuviera en la carpeta actual o en el PATH.
            try { Process.Start(Path.Combine(Environment.SystemDirectory, "taskmgr.exe")); } catch { }
        }

        void PaintRoot()
        {
            // El panel delimita el grupo y, al no ser transparente, recibe el ratón en toda su zona.
            root.Background = palette.Group;
            root.BorderBrush = palette.Edge;
        }

        public void Update(Snapshot s)
        {
            Fill(s);
            last = s;
            Place(s);
        }

        /// <summary>Pone en cada columna su valor y el contenido de su aviso emergente.</summary>
        public void Fill(Snapshot s)
        {
            if (s.Light != light)
            {
                light = s.Light;
                palette = Palette.For(light);
                PaintRoot();
            }

            cCpu.Set(Pct(s.Cpu), s.Cpu / 100, Level(s.Cpu, 65, 85), palette);
            cCpu.SetTip("Procesador", "En uso", Num(s.Cpu, " %"));
            cRam.Set(Pct(s.RamPct), s.RamPct / 100, Level(s.RamPct, 75, 90), palette);
            cRam.SetTip("Memoria RAM",
                "En uso", Gb(s.RamUsedGb) + " (" + Num(s.RamPct, " %") + ")",
                "Libre", Gb(s.RamTotalGb - s.RamUsedGb),
                "Total", Gb(s.RamTotalGb));

            cGpu.Active = cVram.Active = cTemp.Active = cW.Active = s.HasGpu;
            if (s.HasGpu)
            {
                double vramPct = s.VramTotalGb > 0 ? 100 * s.VramUsedGb / s.VramTotalGb : double.NaN;
                cGpu.Set(Pct(s.Gpu), s.Gpu / 100, Level(s.Gpu, 65, 85), palette);
                cVram.Set(double.IsNaN(s.VramUsedGb) ? "–" : s.VramUsedGb.ToString("0.0") + "G", vramPct / 100, Level(vramPct, 75, 90), palette);
                cTemp.Set(Num(s.GpuTemp, "°"), s.GpuTemp / 95, Level(s.GpuTemp, 72, 83), palette);
                cW.Set(Num(s.GpuW, "W"), s.GpuW / 80, 0, palette);

                // El aviso de GPU resume toda la gráfica, para no perder esos datos si se ocultan
                // las columnas de VRAM, temperatura o vatios.
                string vram = double.IsNaN(s.VramUsedGb) ? "–" : Gb(s.VramUsedGb) + " de " + Gb(s.VramTotalGb);
                string watts = double.IsNaN(s.GpuW) ? "–" : s.GpuW.ToString("0.0") + " W";
                cGpu.SetTip("Gráfica " + s.GpuName, "En uso", Num(s.Gpu, " %"), "Memoria", vram, "Temperatura", Num(s.GpuTemp, " °C"), "Consumo", watts);
                cVram.SetTip("Memoria de la gráfica", "En uso", vram + " (" + Num(vramPct, " %") + ")");
                cTemp.SetTip("Temperatura de la gráfica", "Ahora", Num(s.GpuTemp, " °C"));
                cW.SetTip("Consumo de la gráfica", "Ahora", watts);
            }

            // El consumo total del equipo solo se puede medir cuando funciona con batería.
            cBat.Active = s.HasBattery && s.OnBattery && !double.IsNaN(s.BatW);
            if (cBat.Active)
            {
                cBat.Set(Num(s.BatW, "W"), s.BatW / 60, Level(s.BatW, 30, 45), palette);
                cBat.SetTip("Consumo del equipo", "Ahora", s.BatW.ToString("0.0") + " W", "Batería", s.BatPct + " %");
            }
        }

        static string Gb(double v) { return v.ToString("0.0") + " GB"; }

        /// <summary>Diagnóstico: dibuja en una imagen el contenido de todos los avisos emergentes,
        /// para revisarlos sin tener que pasar el ratón por cada columna.</summary>
        public void RenderTips(string path)
        {
            StackPanel all = new StackPanel { Orientation = Orientation.Horizontal, Background = Brushes.White };
            foreach (Column c in cols)
            {
                if (!c.Active) continue;
                UIElement tip = (UIElement)c.Tip.Content;
                c.Tip.Content = null; // un elemento solo puede tener un padre
                all.Children.Add(new Border { Child = tip, BorderBrush = Brushes.Gray, BorderThickness = new Thickness(1), Margin = new Thickness(8), Padding = new Thickness(4), VerticalAlignment = VerticalAlignment.Top });
            }
            all.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            all.Arrange(new Rect(all.DesiredSize));
            RenderTargetBitmap bmp = new RenderTargetBitmap((int)Math.Ceiling(all.DesiredSize.Width * 2), (int)Math.Ceiling(all.DesiredSize.Height * 2), 192, 192, PixelFormats.Pbgra32);
            bmp.Render(all);
            PngBitmapEncoder png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(bmp));
            using (FileStream f = File.Create(path)) png.Save(f);
        }

        void Place(Snapshot s)
        {
            int want = 0;
            foreach (Column c in cols) if (c.Active && !hidden.Contains(c.Name)) want++;
            // Si lo elegido no está disponible en este equipo, se muestra todo.
            bool all = want == 0;
            if (all) foreach (Column c in cols) if (c.Active) want++;

            double scale = s.Scale;
            double right = 0;
            int n = 0;
            if (s.StartLeft >= 0)
            {
                right = s.StartLeft / scale - Gap;
                double avail = right - (s.LeftLimit / scale + Gap) - 2 * Pad;
                n = Math.Min(want, (int)Math.Floor(avail / Column.Width));
            }
            if (n < Math.Min(2, want) && s.TrayLeft > 0)
            {
                // Barra alineada a la izquierda (sin hueco junto a Inicio): se coloca junto a la bandeja.
                right = s.TrayLeft / scale - Gap;
                n = want;
            }

            if (n < 1 || s.Fullscreen || s.Bar.Bottom <= s.Bar.Top)
            {
                if (IsVisible) Hide();
                return;
            }

            // [LECCIÓN] Otro programa puede minimizar el widget: lo hizo la herramienta de control de
            // pantalla durante las pruebas. Como no tiene botón en la barra, no habría forma de
            // recuperarlo a mano, así que se restaura solo, sin tomar el foco.
            const int SW_SHOWNOACTIVATE = 4;
            if (hwnd != IntPtr.Zero && Native.IsIconic(hwnd)) Native.ShowWindow(hwnd, SW_SHOWNOACTIVATE);

            // Si no caben todas, se descartan las columnas del final.
            int shown = 0;
            foreach (Column c in cols)
            {
                bool vis = c.Active && (all || !hidden.Contains(c.Name)) && shown < n;
                if (vis) shown++;
                Visibility v = vis ? Visibility.Visible : Visibility.Collapsed;
                if (c.Root.Visibility != v) c.Root.Visibility = v;
            }

            double w = shown * Column.Width + 2 * Pad, h = (s.Bar.Bottom - s.Bar.Top) / scale;
            double left = right - w, top = s.Bar.Top / scale;
            if (Math.Abs(Width - w) > 0.1) Width = w;
            if (Math.Abs(Height - h) > 0.1) Height = h;
            if (Math.Abs(Left - left) > 0.1) Left = left;
            if (Math.Abs(Top - top) > 0.1) Top = top;
            if (!IsVisible) Show();
            StayAboveTaskbar();
        }

        /// <summary>Si la barra de tareas ha quedado por encima de la ventana, la vuelve a colocar
        /// justo delante de ella.</summary>
        // [LECCIÓN] La regla "una ventana con dueño queda siempre por encima de su dueño" resultó
        // no ser toda la verdad. Cuando el widget toma el foco (lo hace él mismo al abrir el menú),
        // Windows sube la barra de tareas y la deja por delante: el widget seguía ahí, pero tapado,
        // y no volvía. Se descubrió al probar el menú con ratón real; antes solo se había
        // comprobado el orden de las ventanas en reposo. Ahora se revisa en cada lectura.
        void StayAboveTaskbar()
        {
            const uint GW_HWNDPREV = 3, SWP_NOSIZE = 0x1, SWP_NOMOVE = 0x2, SWP_NOACTIVATE = 0x10;
            if (hwnd == IntPtr.Zero || !IsVisible) return;

            // ¿Está la barra entre las ventanas que tenemos por delante?
            bool barAbove = false;
            IntPtr w = hwnd;
            for (int i = 0; i < 200 && !barAbove; i++)
            {
                w = Native.GetWindow(w, GW_HWNDPREV);
                if (w == IntPtr.Zero) break;
                barAbove = w == OwnerHandle;
            }
            if (!barAbove) return;

            // Se inserta detrás de la ventana que la barra tiene justo delante, es decir, entre
            // ambas. Si la barra es la primera de todas, HWND_TOP (cero) nos pone los primeros.
            IntPtr justAboveBar = Native.GetWindow(OwnerHandle, GW_HWNDPREV);
            Native.SetWindowPos(hwnd, justAboveBar, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
        }

        static int Level(double v, double warn, double crit)
        {
            if (double.IsNaN(v)) return 0;
            return v >= crit ? 2 : (v >= warn ? 1 : 0);
        }

        static string Pct(double v) { return Num(v, "%"); }

        static string Num(double v, string unit)
        {
            return double.IsNaN(v) ? "–" : Math.Round(v).ToString("0") + unit;
        }
    }

    // ---------------------------------------------------------------- Aplicación

    sealed class App : Application
    {
        Overlay win;
        volatile bool stop;

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            // Todas las lecturas van en un hilo aparte: el hilo de la ventana nunca se bloquea.
            // [LECCIÓN] Aquí no es solo buena práctica. Una ventana con dueño en otro proceso
            // comparte cola de entrada con él: si este hilo se quedara esperando, la barra de
            // tareas podría dejar de responder. Es el coste del truco de la "ventana con dueño".
            Thread t = new Thread(Loop);
            t.IsBackground = true;
            t.Name = "sensores";
            t.Start();
        }

        protected override void OnExit(ExitEventArgs e)
        {
            stop = true;
            base.OnExit(e);
        }

        void Loop()
        {
            Sensors sensors = new Sensors();
            BarLocator locator = new BarLocator();
            Program.Read(sensors, locator); // la CPU se mide entre dos lecturas
            Thread.Sleep(500);
            while (!stop)
            {
                // [LECCIÓN] Esta pausa nació de un accidente: una captura de comprobación salió con
                // el fondo de la pantalla de bloqueo porque el equipo se había bloqueado durante
                // las pruebas. De ahí la idea de no leer nada cuando nadie mira.
                if (Program.UserState() == 1) // pantalla bloqueada o salvapantallas: nada que mostrar
                {
                    Thread.Sleep(3000);
                    continue;
                }
                Snapshot s = Program.Read(sensors, locator);
                try { Dispatcher.BeginInvoke(new Action<Snapshot>(Apply), s); } catch { }
                Thread.Sleep(1000);
            }
        }

        void Apply(Snapshot s)
        {
            if (stop) return;
            if (s.Taskbar == IntPtr.Zero)
            {
                if (win != null && win.IsVisible) win.Hide();
                return;
            }
            // Si el Explorador se reinicia, su barra (y con ella nuestra ventana) se destruye: se crea otra.
            // [IA-REVISAR] Razonado, no probado: nunca se reinició el Explorador con el widget en marcha.
            if (win == null || win.OwnerHandle != s.Taskbar)
            {
                if (win != null) { Overlay old = win; win = null; try { old.Close(); } catch { } }
                win = new Overlay(s.Taskbar);
                win.Closed += delegate(object sender, EventArgs e) { if (ReferenceEquals(sender, win)) win = null; };
            }
            win.Update(s);
        }
    }

    static class Program
    {
        /// <summary>Opción --sin-pausa: no detener las lecturas con la sesión bloqueada (para pruebas).</summary>
        public static bool NoPause;

        public static Snapshot Read(Sensors sensors, BarLocator locator)
        {
            Snapshot s = new Snapshot();
            try { sensors.Fill(s); } catch { }
            try { locator.Fill(s); } catch { }
            try
            {
                object v = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "SystemUsesLightTheme", 0);
                s.Light = v is int && (int)v != 0;
            }
            catch { }
            int state = UserState();
            s.Fullscreen = state == 2 || state == 3;
            return s;
        }

        /// <returns>1 = sesión bloqueada o salvapantallas, 2 = aplicación a pantalla completa,
        /// 3 = Direct3D a pantalla completa; otros valores = uso normal.</returns>
        public static int UserState()
        {
            if (NoPause) return 0;
            try
            {
                int state;
                return Native.SHQueryUserNotificationState(out state) == 0 ? state : 0;
            }
            catch { return 0; }
        }

        [STAThread]
        static void Main(string[] args)
        {
            Native.SetProcessDPIAware();

            if (args.Length == 2 && args[0] == "--dump")
            {
                Dump(args[1]);
                return;
            }
            if (args.Length == 2 && args[0] == "--bench")
            {
                Bench(args[1]);
                return;
            }
            if (args.Length == 2 && args[0] == "--avisos")
            {
                Tips(args[1]);
                return;
            }

            NoPause = args.Length == 1 && args[0] == "--sin-pausa";

            bool first;
            using (new Mutex(true, "MonitorBarra.InstanciaUnica", out first))
            {
                if (!first) return; // ya hay uno en marcha
                new App().Run();
            }
        }

        /// <summary>Diagnóstico: guarda en un PNG el contenido de los avisos emergentes con datos reales.</summary>
        static void Tips(string path)
        {
            Sensors sensors = new Sensors();
            BarLocator locator = new BarLocator();
            Read(sensors, locator);
            Thread.Sleep(1000);
            Snapshot s = Read(sensors, locator);
            Overlay o = new Overlay(s.Taskbar); // no llega a mostrarse
            o.Fill(s);
            o.RenderTips(path);
        }

        /// <summary>Diagnóstico: coste en CPU de cada grupo de lecturas (20 repeticiones).</summary>
        // [LECCIÓN] Este modo se añadió a mitad del desarrollo, cuando la primera explicación del
        // exceso de CPU resultó incompleta. Medir cada parte por separado señaló al culpable real.
        static void Bench(string path)
        {
            Process p = Process.GetCurrentProcess();
            StringBuilder sb = new StringBuilder();
            Stopwatch sw = Stopwatch.StartNew();
            Sensors sensors = new Sensors();
            BarLocator locator = new BarLocator();
            p.Refresh();
            sb.AppendLine("init: " + sw.ElapsedMilliseconds + " ms reloj, " + (int)p.TotalProcessorTime.TotalMilliseconds + " ms CPU");
            string[] names = { "sensores", "barra+UIA", "lectura completa" };
            for (int k = 0; k < 3; k++)
            {
                p.Refresh();
                double c0 = p.TotalProcessorTime.TotalMilliseconds;
                sw.Restart();
                for (int i = 0; i < 20; i++)
                {
                    Snapshot s = new Snapshot();
                    if (k == 0) sensors.Fill(s);
                    else if (k == 1) locator.Fill(s);
                    else Read(sensors, locator);
                }
                p.Refresh();
                sb.AppendLine(names[k] + " x20: " + sw.ElapsedMilliseconds + " ms reloj, " + (int)(p.TotalProcessorTime.TotalMilliseconds - c0) + " ms CPU");
            }
            File.WriteAllText(path, sb.ToString());
        }

        /// <summary>Diagnóstico: escribe una lectura en un archivo de texto y termina.</summary>
        static void Dump(string path)
        {
            Sensors sensors = new Sensors();
            BarLocator locator = new BarLocator();
            Read(sensors, locator);
            Thread.Sleep(1000);
            Snapshot s = Read(sensors, locator);
            CultureInfo c = CultureInfo.InvariantCulture;
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("cpu=" + s.Cpu.ToString("0.0", c));
            sb.AppendLine("ram=" + s.RamPct.ToString("0.0", c) + " (" + s.RamUsedGb.ToString("0.00", c) + "/" + s.RamTotalGb.ToString("0.00", c) + " GB)");
            sb.AppendLine("gpu=" + s.HasGpu + " '" + s.GpuName + "' uso=" + s.Gpu.ToString("0", c) + " vram=" + s.VramUsedGb.ToString("0.00", c) + "/" + s.VramTotalGb.ToString("0.00", c) + " temp=" + s.GpuTemp.ToString("0", c) + " w=" + s.GpuW.ToString("0.00", c));
            sb.AppendLine("bateria=" + s.HasBattery + " enBateria=" + s.OnBattery + " cargando=" + s.Charging + " pct=" + s.BatPct + " w=" + s.BatW.ToString("0.00", c));
            sb.AppendLine("barra=" + s.Taskbar + " rect=" + s.Bar.Left + "," + s.Bar.Top + "," + s.Bar.Right + "," + s.Bar.Bottom + " escala=" + s.Scale.ToString("0.00", c));
            sb.AppendLine("inicioIzq=" + s.StartLeft + " limiteIzq=" + s.LeftLimit + " bandejaIzq=" + s.TrayLeft);
            sb.AppendLine("temaClaro=" + s.Light + " pantallaCompleta=" + s.Fullscreen);
            File.WriteAllText(path, sb.ToString());
        }
    }
}
