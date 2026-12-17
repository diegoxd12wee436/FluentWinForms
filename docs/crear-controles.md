# Crear tu propio control Fluent

FluentWinForms ofrece dos caminos y un híbrido. Elige el más pequeño que resuelva tu caso:

| Camino | Cuándo usarlo | Base |
|---|---|---|
| Declarativo | Una forma propia dentro de un control existente (slider, knob, medidor) | `FluentElement.Design(...).Draw(...)` |
| Por clase | Un control con propiedades, eventos, foco y accesibilidad (gauge, reproductor) | `: ModernControlBase` + `PaintSkia` |
| Híbrido | Árbol declarativo con una capa de dibujo encima | `VisualNode` + `Draw` / `PaintSkia` |

---

## 1. Declarativo: `Draw` + `HitTest` + `OnPointer`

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

- El canvas llega **trasladado al nodo y recortado a su rect**; el contexto trabaja en DIPs.
- `HitTest` recibe el punto en DIPs **locales al nodo**. Si devuelve `false`, ese nodo no es objetivo y el padre puede recibir el impacto.
- `OnPointer` entrega `Entered → Moved`, `Pressed → Moved → Released` y `Canceled` al perder la captura.
- Al presionar un nodo con `OnPointer`, el motor toma la captura del ratón: el nodo sigue recibiendo `Moved`/`Released` aunque el puntero salga del control. No hace falta `Capture = true`.
- En `Released`, `e.Handled = true` suprime el `OnClick` del nodo (arrastre sin clic final).

### Contexto de dibujo

| Miembro | Descripción |
|---|---|
| `Canvas` | `SKCanvas` ya trasladado y recortado |
| `Width` / `Height` | Tamaño del nodo en DIPs |
| `Density` / `Px(dip)` | Factor DPI y conversión a píxeles físicos |
| `IsHovered` / `IsPressed` / `IsFocused` / `IsEnabled` | Estado visual actual |
| `Line`, `Circle`, `Rectangle`, `Polygon`, `Polyline`, `Arc`, `Text` | Primitivas fluidas (`ctx.Line(...).Circle(...)`) |
| `MeasureText` | Ancho del texto en DIPs con la misma fuente del motor |
| `Parse` | Hex estricto `#RGB`, `#RGBA`, `#RRGGBB`, `#AARRGGBB`; lanza con el valor ofensor |

### Evento de puntero

| Miembro | Descripción |
|---|---|
| `Kind` | `Entered`, `Moved`, `Exited`, `Pressed`, `Released`, `Canceled` |
| `Position` | Puntero en DIPs, local al nodo |
| `ScenePosition` | Puntero en DIPs, local al control |
| `Size` | Tamaño del nodo en DIPs |
| `IsOver` | El puntero cae en la forma del nodo (respeta `HitTest`) |
| `Button` | Botón implicado |
| `Handled` | Suprime el clic posterior al soltar |

Si el nodo golpeado no tiene `PointerHandler`, el evento sube al ancestro más cercano que sí lo tenga.

---

## 2. Por clase: `PaintSkia`

Para un control con propiedades, eventos y accesibilidad. El ejemplo completo es
[`samples/CustomControls/GaugeControl.cs`](../samples/CustomControls/GaugeControl.cs).

```csharp
[ToolboxItem(true)]
[DefaultProperty(nameof(Value))]
public sealed class GaugeControl : ModernControlBase
{
    private float _value = 50f;

    public float Value
    {
        get => _value;
        set { _value = Math.Clamp(value, 0f, 100f); StartAnimation(); RefreshVisuals(); }
    }

    protected override void PaintSkia(SKCanvas canvas, SKRect contentRect, SKRect paddedRect)
    {
        // Dibujo completo con Skia. Nada de GDI.
    }

    protected override bool CustomAnimationLoop(float dt, float step)
    {
        // Devuelve true mientras queden frames por animar.
        return false;
    }

    protected internal override AccessibleRole AccessibilityRole => AccessibleRole.Indicator;
}
```

Puntos clave:

- `PaintSkia` se llama con el canvas del control; no lo dispongas.
- `CustomAnimationLoop` recibe `dt` en milisegundos; devolver `true` mantiene el motor pidiendo frames.
- `StartAnimation()` (protegido) arranca la animación tras cambiar el estado.
- `RefreshVisuals()` invalida el control y actualiza el glow.
- La accesibilidad se declara con `AccessibilityRole` / `AccessibilityState` / `PerformAccessibleAction`.
- Todos los recursos Skia propios (paint, font) se liberan en `Dispose(bool)`; los typefaces del caché compartido no.

---

## 3. Híbrido: árbol + dibujo propio

Un control con `VisualNode` puede además sobrescribir `PaintSkia`; se pinta como capa final sobre el árbol. Dentro del árbol, cada nodo puede tener su propio `Draw`:

```csharp
var card = FluentElement.Design("card")
    .Layout(20, 20, 280, 160)
    .Background("#FFFFFF")
    .BorderRadius(12)
    .Draw(ctx => ctx.Rectangle(0, 0, ctx.Width, 2, "#0078D4"))
    .Apply(this);
```

`DrawShapes(draw, overChildren: true)` pinta después de los hijos, útil para bordes, agujas o badges que deben quedar por encima.

---

## Reglas y trampas

1. **DIPs, no píxeles.** Usa `ctx.Width`, `ctx.Height` y `ctx.Px(...)`. El motor ya aplica el DPI.
2. **No salgas del rect.** El canvas está recortado; para dibujar fuera necesitas otro nodo.
3. **No dispongas el canvas** ni guardes el contexto para después.
4. **No crees `SKPaint` por primitiva en bucles calientes.** Reutiliza uno en tu control; los helpers ya reutilizan uno por hilo.
5. **Hilo UI.** Dibujo y propiedades se tocan desde el hilo de UI.
6. **Estados.** Si tu dibujo depende de `value`, `RefreshVisuals()` o `Invalidate()` después de cambiarlo.
7. **Sin `VisualNode`**, `PaintSkia` es la única capa. Con `VisualNode`, es la última.
8. **Accesibilidad.** Un control interactivo debe declarar rol y responder a `PerformAccessibleAction`.

---

## Verificación

```powershell
dotnet build FluentWinForms.slnx -c Debug -warnaserror
dotnet test FluentWinForms.Tests/FluentWinForms.Tests.csproj -c Debug
```

Los ejemplos de esta guía se compilan como código real: `samples/CustomControls` es un
proyecto aparte **sin** `InternalsVisibleTo`, así que el gauge solo puede usar la API
pública; `FluentWinForms.Tests/DxSnippets.cs` compila los fragmentos declarativos. Si la
API cambia, el build falla antes de que la documentación mienta.
