#nullable enable
using System.Drawing;
using System.Windows.Forms;

namespace FluentWinForms.Core
{
    /// <summary>
    /// Tipo de evento de puntero entregado a un nodo.
    /// EN: Pointer event kind delivered to a node.
    /// </summary>
    public enum FluentPointerEventKind
    {
        /// <summary>EN: Pointer entered the node. ES: El puntero entró al nodo.</summary>
        Entered = 0,

        /// <summary>EN: Pointer moved over the node. ES: El puntero se movió sobre el nodo.</summary>
        Moved = 1,

        /// <summary>EN: Pointer left the node. ES: El puntero salió del nodo.</summary>
        Exited = 2,

        /// <summary>EN: Primary button pressed on the node. ES: Botón principal presionado sobre el nodo.</summary>
        Pressed = 3,

        /// <summary>EN: Button released. ES: Botón liberado.</summary>
        Released = 4,

        /// <summary>EN: Delivery cancelled (lost capture, disabled, hidden or disposed). ES: Entrega cancelada (captura perdida, deshabilitado, oculto o liberado).</summary>
        Canceled = 5
    }

    /// <summary>
    /// Evento de puntero para un nodo. Las coordenadas están en DIPs y son
    /// locales al nodo; <see cref="Handled"/> permite suprimir el clic posterior.
    /// EN: Pointer event for a node. Coordinates are DIPs local to the node;
    /// <see cref="Handled"/> suppresses the following click.
    /// </summary>
    public sealed class FluentPointerEvent
    {
        internal FluentPointerEvent(
            FluentPointerEventKind kind,
            PointF position,
            SizeF size,
            PointF scenePosition,
            bool isOver,
            MouseButtons button)
        {
            Kind = kind;
            Position = position;
            Size = size;
            ScenePosition = scenePosition;
            IsOver = isOver;
            Button = button;
            Handled = false;
        }

        /// <summary>EN: Event kind. ES: Tipo de evento.</summary>
        public FluentPointerEventKind Kind { get; }

        /// <summary>EN: Pointer position in DIPs, local to the node. ES: Posición del puntero en DIPs, local al nodo.</summary>
        public PointF Position { get; }

        /// <summary>EN: Node size in DIPs. ES: Tamaño del nodo en DIPs.</summary>
        public SizeF Size { get; }

        /// <summary>EN: Pointer position in DIPs, local to the host control. ES: Posición del puntero en DIPs, local al control host.</summary>
        public PointF ScenePosition { get; }

        /// <summary>
        /// EN: Pointer is inside the node shape (respects the hit-test predicate).
        /// ES: El puntero está dentro de la forma del nodo (respeta el predicado).
        /// </summary>
        public bool IsOver { get; }

        /// <summary>EN: Button involved in the event, if any. ES: Botón implicado en el evento, si lo hay.</summary>
        public MouseButtons Button { get; }

        /// <summary>
        /// EN: Set to true to suppress the node click after a drag. Ignored on
        /// every kind except <see cref="FluentPointerEventKind.Released"/>.
        /// ES: Ponlo a true para suprimir el clic tras un arrastre. Se ignora
        /// salvo en <see cref="FluentPointerEventKind.Released"/>.
        /// </summary>
        public bool Handled { get; set; }
    }
}
