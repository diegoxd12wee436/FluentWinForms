#nullable enable
using System;
using System.Windows.Forms;

namespace FluentWinForms.Core
{
    public abstract partial class ModernControlBase
    {
        /// <summary>
        /// Rol que expone el control a las tecnologías de asistencia. Los
        /// controles interactivos lo sobrescriben (botón, check...); un
        /// contenedor se queda como Client.
        /// </summary>
        protected virtual AccessibleRole AccessibilityRole => AccessibleRole.Client;

        protected virtual AccessibleStates AccessibilityState => AccessibleStates.None;

        protected override AccessibleObject CreateAccessibilityInstance()
            => new ModernControlAccessibleObject(this);

        /// <summary>
        /// Acción por defecto del control (Enter/Espacio y lectores de
        /// pantalla). Replica el clic del ratón: acción del nodo + evento Click.
        /// </summary>
        protected virtual void PerformAccessibleAction()
        {
            if (!Enabled || IsDisposed) return;

            // Mismo nodo que dispararía el ratón: el pulsado/bajo el cursor o,
            // si no hay puntero, el primero del árbol con acción configurada.
            RenderNode? node = _currentPressedNode ?? _currentHoveredNode ?? FindActionableNode(_visualNode);
            node?.OnClickAction?.Invoke(node);
            OnClick(EventArgs.Empty);
        }

        private static RenderNode? FindActionableNode(RenderNode? node)
        {
            if (node == null) return null;
            if (node.OnClickAction != null) return node;

            for (int i = 0; i < node.Children.Count; i++)
            {
                RenderNode? found = FindActionableNode(node.Children[i]);
                if (found != null) return found;
            }
            return null;
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (Enabled && (e.KeyCode == Keys.Enter || e.KeyCode == Keys.Space))
            {
                PerformAccessibleAction();
                e.Handled = true;
                e.SuppressKeyPress = true;
                return;
            }

            base.OnKeyDown(e);
        }

        private sealed class ModernControlAccessibleObject : ControlAccessibleObject
        {
            private readonly ModernControlBase _owner;

            public ModernControlAccessibleObject(ModernControlBase owner) : base(owner)
                => _owner = owner;

            public override string? Name
            {
                get => string.IsNullOrEmpty(base.Name) ? _owner.Text : base.Name;
                set => base.Name = value;
            }

            public override AccessibleRole Role
            {
                get
                {
                    // El AccessibleRole público de Control manda si la app lo
                    // fijó explícitamente (permite etiquetas, paneles...).
                    AccessibleRole configured = _owner.AccessibleRole;
                    if (configured != AccessibleRole.Default) return configured;

                    AccessibleRole role = _owner.AccessibilityRole;
                    return role != AccessibleRole.Default ? role : base.Role;
                }
            }

            public override AccessibleStates State
            {
                get
                {
                    AccessibleStates state = base.State;
                    if (!_owner.Enabled) state |= AccessibleStates.Unavailable;
                    state |= _owner.AccessibilityState;
                    return state;
                }
            }

            public override string? DefaultAction
            {
                get
                {
                    AccessibleRole role = _owner.AccessibleRole;
                    if (role == AccessibleRole.Default) role = _owner.AccessibilityRole;
                    return role == AccessibleRole.PushButton ? "Presionar" : base.DefaultAction;
                }
            }

            public override void DoDefaultAction()
            {
                if (_owner.Enabled && !_owner.IsDisposed)
                    _owner.PerformAccessibleAction();
            }
        }
    }
}
