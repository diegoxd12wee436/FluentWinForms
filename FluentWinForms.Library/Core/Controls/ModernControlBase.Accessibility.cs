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
        internal virtual AccessibleRole AccessibilityRole => AccessibleRole.Client;

        internal virtual AccessibleStates AccessibilityState => AccessibleStates.None;

        protected override AccessibleObject CreateAccessibilityInstance()
            => new ModernControlAccessibleObject(this);

        /// <summary>
        /// Acción por defecto del control (Enter/Espacio y lectores de
        /// pantalla). Replica el clic del ratón: acción del nodo + evento Click.
        /// </summary>
        internal virtual void PerformAccessibleAction()
        {
            if (!Enabled || IsDisposed) return;

            RenderNode? node = _visualNode;
            node?.OnClickAction?.Invoke(node);
            OnClick(EventArgs.Empty);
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
                => _owner.AccessibilityRole == AccessibleRole.PushButton
                    ? "Presionar"
                    : base.DefaultAction;

            public override void DoDefaultAction()
            {
                if (_owner.Enabled && !_owner.IsDisposed)
                    _owner.PerformAccessibleAction();
            }
        }
    }
}
