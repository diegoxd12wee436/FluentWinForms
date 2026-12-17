<div align="center">
  

# 🚀 FluentWinForms 
<img width="1536" height="427" alt="FluentWinForms" src="https://github.com/user-attachments/assets/b104a692-a03f-4cce-ae65-fa92d87637c9" />

*Real Blur · Glassmorphism · Smooth Animations · Pure C# · No XAML · No MVVM*


![Status](https://img.shields.io/badge/Status-En%20Desarrollo%20(WIP)-orange)
![License](https://img.shields.io/badge/License-MIT-green)

*[Read the English version below](#english-version)*

*[The engine running (Demo)](#demo-test)*
</div>

## 📖 La historia detrás de este motor

¡Hola! Soy un estudiante de 19 años. Desde donde yo lo veo, casi todos mis compañeros de clase ya miran WinForms como algo "viejo". Creen que para hacer interfaces bonitas y modernas (como las de WinUI) si o si tienen que aprender XAML y enredarse con MVVM. Al final, se frustran tanto que tiran la toalla y dejan C# botado. No todos lo ven con buena percepción; lo consideran algo viejo, no moderno.

**Por eso hice este motor:** para que podamos seguir codificando en C# puro, usando una API súper directa, fácil de leer (como si fuera CSS), y al mismo tiempo tener efectos brutales (glassmorphism, blur de verdad, sombras dinámicas) controlando el renderizado al máximo con **SkiaSharp** y **GDI**.

> **Nota:** Este proyecto no está en contra de WinUI ni WPF. Son frameworks poderosos, pero mi objetivo es ofrecer un camino alternativo para estudiantes y desarrolladores que quieran diseño moderno sin dejar WinForms :')

> ¡Este es un proyecto para la comunidad, hecho por la comunidad! Necesito de su ayuda para llevar FluentWinForms al siguiente nivel. ¿Encontraste un bug? ¿Tienes una idea? ¡Tu contribución es bienvenida y profundamente apreciada :')

---

## ✨ Lo más salvaje del motor (Características)

* 🪟 **Glassmorphism Real:** Nada de colores transparentes; captura el fondo real y le aplica blur dinámico con SkiaSharp.
* 🏎️ **Motor de Animación (120 FPS):** Corre en un hilo aparte (`RenderThread`) con precisión de 1ms. Tu app nunca se va a trabar.
* 🧠 **Rendimiento Inteligente (Zero-Alloc):** Reusa memoria a lo bestia para mantener el consumo de RAM por el suelo y evitar que el Garbage Collector te congele la app.
* 🎨 **100% Personalizable:** ¡Cualquiera puede crear sus propios diseños, controles y estilos desde cero fácilmente!
* 🖱️ **¡Soporte Drag & Drop!** ¿Te cuadra más el diseñador visual? No hay falla. El motor está preparado para que arrastrés los controles directamente desde la caja de herramientas de Visual Studio.
* 🎯 **DPI-Aware:** Nitidez perfecta en cualquier escala de pantalla (monitores 4K o escalado Windows).
* 📦 **Layout Moderno:** Usá `AutoFitGrid`, `VerticalStack` y `HorizontalStack` bien responsivos.
* 🔄 **Para Todos:** Corre al cien desde **.NET Framework 4.8** hasta **.NET 10** *(en desarrollo aún, ya que no todas las librerías de Skia son estables en las versiones más nuevas)*.

---

## 🛠️ Cómo crear botones actualmente

La forma recomendada es usar `FluentElement.Design(...)` para crear el control completo y encadenar estilos, estados y eventos con la Fluent API.

Primero, importa el namespace y la fábrica semántica:

```csharp
using FluentWinForms.Core;
using FluentWinForms.Custom_Controls;
using static FluentWinForms.Core.F;
```

### Botón principal

```csharp
var saveButton = FluentElement.Design("btn-save")
    .Layout(20, 20, 180, 48)
    .Text("Guardar")
    .FontSize(14)
    .Bold()
    .TextColor("#FFFFFF")
    .Background("#0055FF")
    .BorderRadius(12)
    .Shadow(2)
    .Glow("#0055FF", 14)
    .Hover(bg: "#0044DD", scale: 1.03, translateY: -2)
    .Press(scale: 0.96)
    .Ripple("#40FFFFFF")
    .HandCursor()
    .AnimateEase(180)
    .Tooltip("Guardar cambios")
    .OnClick(() => MessageBox.Show("Cambios guardados"))
    .Apply(this);
```

`Apply(this)` crea el control, lo posiciona y lo agrega al formulario actual.

### Botón con la fábrica `F.Button(...)`

La fábrica `F.Button(...)` simplifica los botones comunes y ya incluye cursor de mano, escala al presionar y animación ease:

```csharp
var deleteButton = F.Button("btn-delete")
    .Layout(20, 82, 180, 48)
    .Text("Eliminar")
    .TextColor("#FFFFFF")
    .Background("#E53935")
    .BorderRadius(12)
    .Ripple("#FF000040")
    .Hover(bg: "#C62828", scale: 1.02)
    .Apply(this);
```

Puedes usar `F.Button(...)` o `FluentElement.Design(...)`; ambos devuelven el control real al ejecutar `.Apply(...)`.

---

## 🧩 Crear tu propio control

No hace falta heredar del motor: puedes dibujar tu propia forma, limitar la zona de clic y recibir el arrastre con tres hooks.

```csharp
float value = 0.4f;

var slider = FluentElement.Design("slider")
    .Layout(24, 24, 220, 48)
    .Draw(ctx => ctx
        .Line(24, 24, ctx.Width - 24, 24, "#365164", 2)
        .Circle(24 + ((ctx.Width - 48) * value), 24, 8, "#6BA9CC"))
    .HitTest(p => Math.Abs(p.X - (24 + (220 - 48) * value)) <= 14)
    .OnPointer(e =>
    {
        if (e.Kind == FluentPointerEventKind.Moved)
            value = Math.Clamp((e.ScenePosition.X - 24) / 172f, 0f, 1f);
    })
    .Apply(this);
```

- `Draw` recibe un `FluentDrawContext` en DIPs (`Line`, `Circle`, `Rectangle`, `Polygon`, `Arc`, `Text`).
- `HitTest` limita el impacto a la forma del thumb; fuera de ella el nodo no responde.
- `OnPointer` entrega `Entered/Moved/Exited/Pressed/Released/Canceled` con captura. `e.Handled = true` al soltar evita el clic tras un arrastre.

Para controles con propiedades y accesibilidad, hereda de `ModernControlBase` y sobrescribe `PaintSkia` + `CustomAnimationLoop`. El gauge completo está en [`samples/CustomControls/GaugeControl.cs`](samples/CustomControls/GaugeControl.cs) y la guía en [`docs/crear-controles.md`](docs/crear-controles.md).

---

## ✨ Glow CSS con overlay Skia (automático)

El glow de los `FluentElement` se dibuja en una **ventana hija layered** detrás de los controles, con Skia y sin GDI+. Se activa solo: cuando un control con `.Glow(...)` o una sombra visible se agrega a un padre, el overlay se crea automáticamente. No hace falta configurarlo.

```csharp
var btn = FluentElement.Design("save").Glow("#0055ff", 14).Apply(this);
```

Requisitos y límites:
- El ejecutable debe declarar **Windows 10/11 en su manifiesto** (`supportedOS`). Sin eso Windows aplica el modo de compatibilidad de Windows 7 y `WS_EX_LAYERED` falla en ventanas hijas (error 87). `FluentWinForms/app.manifest` es el ejemplo.
- Una capa por padre. El coste es un bitmap del tamaño del cliente y un `UpdateLayeredWindow` por repintado.
- `ModernGlowOverlay.Enabled = false` antes de crear los forms desactiva el overlay globalmente.
- El overlay va **detrás** de los controles: el cuerpo tapa su parte del halo y el borde exterior sigue visible.

---

## 🌌 FluentWinUiVerse: Comunidad Abierta

Inspirado en páginas brutales como *uiverse.io*, este proyecto va a tener **FluentWinUiVerse**: un catálogo de componentes en GitHub Pages donde cualquiera de la comunidad podrá compartir controles y estilos creados con este motor.

---

## 🗺️ Roadmap (Lo que viene)

- [x] `ModernGlassPanel` — Glassmorphism con blur de verdad.
- [x] `ModernThemeToggle` — 10 estilos de toggle con animación.
- [x] `AnimationManager vMax` — Motor de animación súper preciso.
- [x] `BitmapPool` — Gestión de memoria gráfica que no gasta de más.
- [x] `LayoutEngine` — AutoFitGrid, VerticalStack, HorizontalStack.
- [ ] `ModernButton` — Botones Fluent con efecto ripple.
- [ ] `ModernCard` — Cards que se elevan y tienen sombra.
- [ ] `ModernSlider` — Slider con estilo WinUI.
- [ ] `ModernNotification` — Toast notifications nativas.
- [ ] `ModernDialog` — Diálogos modales como los de Windows 11.
- [ ] Lanzamiento de **FluentWinUiVerse** (La galería de la comunidad).
- [ ] Tirar el paquete a NuGet público.

---

### **🪟 ModernFormManager — Bordes redondeados + Acrílico**

✅ Bordes suaves con `ModernFormOverlay` y `UpdateLayeredWindow`.

✅ Acrílico nativo en Windows 11.

✅ Fallback de desenfoque manual en Windows 10, 8 y 7.

✅ Radio de borde configurable (0–50px).

✅ Arrastre del formulario sin bordes (`EnableDrag`).

---

<div align="center">

## English Version

</div>

## 📖 The story behind this engine

Hi! I'm a 19-year-old student. WinForms is often considered old, but it remains a fast and lightweight platform. I built FluentWinForms to bring modern glass, blur and animation effects to pure C# applications without XAML or MVVM.

## 🛠️ How to create buttons

The recommended API is `FluentElement.Design(...)`. It creates a control, applies every chained style, and returns the real control through `.Apply(...)`.

```csharp
using FluentWinForms.Core;
using FluentWinForms.Custom_Controls;
using static FluentWinForms.Core.F;

var saveButton = FluentElement.Design("btn-save")
    .Layout(20, 20, 180, 48)
    .Text("Save")
    .FontSize(14)
    .Bold()
    .TextColor("#FFFFFF")
    .Background("#0055FF")
    .BorderRadius(12)
    .Shadow(2)
    .Hover(bg: "#0044DD", scale: 1.03, translateY: -2)
    .Press(scale: 0.96)
    .Ripple("#40FFFFFF")
    .HandCursor()
    .AnimateEase(180)
    .Tooltip("Save changes")
    .OnClick(() => MessageBox.Show("Changes saved"))
    .Apply(this);
```

For a shorter button setup, use `F.Button(...)`. It starts with a hand cursor, press scale and easing animation:

```csharp
var deleteButton = F.Button("btn-delete")
    .Layout(20, 82, 180, 48)
    .Text("Delete")
    .TextColor("#FFFFFF")
    .Background("#E53935")
    .BorderRadius(12)
    .Ripple("#FF000040")
    .Hover(bg: "#C62828", scale: 1.02)
    .Apply(this);
```

Both approaches use the same fluent styling API and add the resulting `FluentElement` to the parent passed to `.Apply(...)`.

---

## 🧩 Build your own control

You don't need to inherit from the engine: draw your own shape, restrict the hit area and receive drag events with three hooks.

```csharp
float value = 0.4f;

var slider = FluentElement.Design("slider")
    .Layout(24, 24, 220, 48)
    .Draw(ctx => ctx
        .Line(24, 24, ctx.Width - 24, 24, "#365164", 2)
        .Circle(24 + ((ctx.Width - 48) * value), 24, 8, "#6BA9CC"))
    .HitTest(p => Math.Abs(p.X - (24 + (220 - 48) * value)) <= 14)
    .OnPointer(e =>
    {
        if (e.Kind == FluentPointerEventKind.Moved)
            value = Math.Clamp((e.ScenePosition.X - 24) / 172f, 0f, 1f);
    })
    .Apply(this);
```

- `Draw` receives a `FluentDrawContext` in DIPs (`Line`, `Circle`, `Rectangle`, `Polygon`, `Arc`, `Text`).
- `HitTest` limits the hit area to the thumb shape; outside it the node does not respond.
- `OnPointer` delivers `Entered/Moved/Exited/Pressed/Released/Canceled` with capture. Set `e.Handled = true` on release to suppress the click after a drag.

For class-based controls with properties and accessibility, derive from `ModernControlBase` and override `PaintSkia` + `CustomAnimationLoop`. The full gauge lives in [`samples/CustomControls/GaugeControl.cs`](samples/CustomControls/GaugeControl.cs) and the guide in [`docs/crear-controles.md`](docs/crear-controles.md).

## ✨ CSS glow with a Skia overlay (automatic)

```csharp
var btn = FluentElement.Design("save")
    .Glow("#0055FF", 14)
    .Apply(this);
```

The executable should declare Windows 10/11 in `app.manifest`. The overlay is created automatically when a control has glow or visible shadow.

---

<div align="center">
  <br>
  <b>Love the idea? Support us with a ⭐ on GitHub!</b>
  <br>
  <b>I thank God 💫 for allowing me to do this project.</b>
</div>
