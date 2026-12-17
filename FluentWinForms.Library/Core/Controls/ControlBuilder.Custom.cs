#nullable enable
using System;
using System.Drawing;

namespace FluentWinForms.Core
{
    public sealed partial class ControlBuilder<T> where T : ModernControlBase
    {
        /// <summary>
        /// Dibujo propio del nodo con Skia. El contexto trabaja en DIPs y el
        /// canvas llega trasladado y recortado al nodo.
        /// EN: Custom Skia drawing for the node. The context works in DIPs and
        /// the canvas arrives translated and clipped to the node.
        /// </summary>
        public ControlBuilder<T> Draw(Action<FluentDrawContext> draw)
        {
            _node.DrawAction = draw;
            return this;
        }

        /// <summary>
        /// Igual que <see cref="Draw"/>; <paramref name="overChildren"/> pinta
        /// después de los hijos (bordes, agujas, badges).
        /// EN: Same as Draw; overChildren paints after the children.
        /// </summary>
        public ControlBuilder<T> DrawShapes(Action<FluentDrawContext> draw, bool overChildren = false)
        {
            _node.DrawAction = draw;
            _node.DrawOverChildren = overChildren;
            return this;
        }

        /// <summary>
        /// Restringe el área de impacto del nodo. El predicado recibe el punto
        /// en DIPs locales al nodo; false = ese nodo no es objetivo.
        /// EN: Restricts the node hit area. The predicate receives the point in
        /// DIPs local to the node; false = this node is not a hit target.
        /// </summary>
        public ControlBuilder<T> HitTest(Func<PointF, bool> predicate)
        {
            _node.HitTestPredicate = predicate;
            return this;
        }

        /// <summary>
        /// Eventos de puntero del nodo (Entered/Moved/Exited/Pressed/Released/Canceled).
        /// EN: Node pointer events (Entered/Moved/Exited/Pressed/Released/Canceled).
        /// </summary>
        public ControlBuilder<T> OnPointer(Action<FluentPointerEvent> handler)
        {
            _node.PointerHandler = handler;
            return this;
        }
    }
}
