#nullable enable
using System;
using FluentWinForms.Core;
using FluentWinForms.Custom_Controls;

namespace FluentWinForms.Tests
{
    /// <summary>
    /// Snippets de la documentación compilados como código real: si la API
    /// cambia, el build falla aquí antes de que el README mienta.
    /// </summary>
    internal static class DxSnippets
    {
        /// <summary>
        /// Slider-rombo declarativo del ejemplo de FluentWinUI: dibujo propio,
        /// zona de impacto limitada al thumb y arrastre con captura.
        /// </summary>
        public static ControlBuilder<FluentElement> DeclarativeSlider(float value = 0.4f)
        {
            return FluentElement.Design("slider")
                .Layout(24, 24, 220, 48)
                .Draw(ctx => ctx
                    .Line(24, 24, ctx.Width - 24, 24, "#365164", 2)
                    .Circle(24 + ((ctx.Width - 48) * value), 24, 8, "#6BA9CC"))
                .HitTest(p => Math.Abs(p.X - (24 + (220 - 48) * value)) <= 14)
                .OnPointer(e =>
                {
                    if (e.Kind == FluentPointerEventKind.Moved)
                        value = Math.Clamp((e.ScenePosition.X - 24) / 172f, 0f, 1f);
                });
        }
    }
}
