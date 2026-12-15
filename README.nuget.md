# FluentWinForms

Motor de UI Fluent para **WinForms sobre SkiaSharp**: blur real, glassmorphism,
animaciones sincronizadas con el refresco del monitor, sombras, acrílico y
controles modernos sin XAML ni MVVM.

## Requisitos

- Windows 10 versión 2004 (build 19041) o superior, o Windows 11.
- .NET 8 (`net8.0-windows10.0.19041.0`) con WinForms.
- El paquete incluye los binarios nativos de SkiaSharp para Win32.

> Esta versión sólo soporta .NET 8+ (no .NET Framework 4.8). El paquete tiene
> como único target `net8.0-windows10.0.19041.0`.

## Instalación

```powershell
dotnet add package FluentWinForms --version 1.0.0-beta.1
```

O desde el administrador de paquetes de Visual Studio:

```powershell
Install-Package FluentWinForms -Version 1.0.0-beta.1
```

## Inicio rápido

```csharp
using FluentWinForms.Core;
using FluentWinForms.Custom_Controls;

var button = FluentElement.Design("guardar")
    .Text("Guardar")
    .OnClick(() => { /* ... */ })
    .Apply(this); // crea el control y lo añade a este formulario

// El motor detecta el refresco real del monitor (60/120/144 Hz...).
AnimationManager.AutoRefreshEnabled = true;
```

El motor arranca al registrar el primer control que anima y ajusta el pacing
al monitor donde vive ese control.

## Qué incluye

- Render Skia con caches por nodo y liberación determinista.
- Blur/acrílico nativo (DWM) en Windows 11 y fallback propio.
- `AnimationManager` con hilo de render dedicado, métricas de frame y ahorro
  adaptativo en batería/CPU alta.
- Accesibilidad (roles, estados y Enter/Espacio) y alto contraste.
- Soporte DPI PerMonitorV2 y multimonitor.

## Enlaces

- Repositorio, demo y documentación: <https://github.com/diegoxd12wee436/FluentWinForms>
- Licencia: MIT
