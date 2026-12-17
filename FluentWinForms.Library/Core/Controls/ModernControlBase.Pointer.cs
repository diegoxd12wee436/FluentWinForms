#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;

namespace FluentWinForms.Core
{
    public abstract partial class ModernControlBase
    {
        // Cadena raíz → nodo golpeado, reutilizada para no asignar por evento.
        private readonly List<RenderNode> _pointerChain = new(16);

        // Nodo que recibe los eventos: el golpeado o su ancestro más cercano con handler.
        private RenderNode? _pointerTarget;

        // Nodo exacto que quedó presionado y mantiene la captura.
        private RenderNode? _pointerPressedNode;

        // Última posición en coordenadas locales del control (píxeles físicos).
        private PointF _lastPointerScene;

        // True si la captura del ratón la tomó el motor para un nodo.
        private bool _pointerCapturedByNode;

        /// <summary>
        /// Busca el primer nodo de la cadena (de profundo a raíz) con handler de puntero.
        /// </summary>
        private RenderNode? FindPointerTarget()
        {
            for (int i = _pointerChain.Count - 1; i >= 0; i--)
            {
                if (_pointerChain[i].PointerHandler != null)
                    return _pointerChain[i];
            }
            return null;
        }

        /// <summary>
        /// Indica si el punto cae dentro de la forma del nodo, respetando el
        /// predicado de impacto. Se usa para `IsOver` y para el clic clásico.
        /// </summary>
        private static bool IsPointOverNode(RenderNode node, PointF scenePt)
        {
            if (!node.IsVisible) return false;
            if (!node.Layout.Contains(scenePt)) return false;

            var predicate = node.HitTestPredicate;
            if (predicate == null) return true;

            var local = new PointF(scenePt.X - node.Layout.X, scenePt.Y - node.Layout.Y);
            return predicate(local);
        }

        private bool DispatchPointer(
            RenderNode? target,
            FluentPointerEventKind kind,
            PointF scenePt,
            MouseButtons button,
            bool isOver)
        {
            if (target?.PointerHandler == null || _dpiScale <= 0.01f) return false;

            var localPhysical = new PointF(scenePt.X - target.Layout.X, scenePt.Y - target.Layout.Y);
            var e = new FluentPointerEvent(
                kind,
                new PointF(localPhysical.X / _dpiScale, localPhysical.Y / _dpiScale),
                new SizeF(target.Layout.Width / _dpiScale, target.Layout.Height / _dpiScale),
                new PointF(scenePt.X / _dpiScale, scenePt.Y / _dpiScale),
                isOver,
                button);

            try
            {
                target.PointerHandler(e);
            }
            catch (Exception ex)
            {
                Trace.TraceError($"[ModernControl API] Error en PointerHandler ({kind}): {ex.Message}");
            }

            return e.Handled;
        }

        /// <summary>
        /// Entrega Entered/Exited/Moved. Con el botón pulsado se respeta la
        /// captura: el nodo presionado sigue recibiendo Moved aunque el puntero
        /// salga de su rect o del control.
        /// </summary>
        private void UpdatePointerMove(PointF scenePt, MouseButtons button)
        {
            _lastPointerScene = scenePt;

            if (_pointerPressedNode != null)
            {
                bool over = IsPointOverNode(_pointerPressedNode, scenePt);
                DispatchPointer(_pointerTarget, FluentPointerEventKind.Moved, scenePt, button, over);
                return;
            }

            var target = FindPointerTarget();

            if (!ReferenceEquals(target, _pointerTarget))
            {
                if (_pointerTarget != null)
                    DispatchPointer(_pointerTarget, FluentPointerEventKind.Exited, scenePt, MouseButtons.None, isOver: false);

                _pointerTarget = target;

                if (target != null)
                    DispatchPointer(target, FluentPointerEventKind.Entered, scenePt, MouseButtons.None, isOver: true);
            }

            if (target != null)
                DispatchPointer(target, FluentPointerEventKind.Moved, scenePt, button, isOver: true);
        }

        /// <summary>
        /// Cancela la captura y avisa con <see cref="FluentPointerEventKind.Canceled"/>.
        /// Se llama al deshabilitar, ocultar, perder la captura o disponer.
        /// </summary>
        private void CancelPointer()
        {
            var target = _pointerTarget;
            var pressed = _pointerPressedNode;

            _pointerTarget = null;
            _pointerPressedNode = null;
            _isMouseDownInternal = false;

            if (pressed != null) pressed.IsPressed = false;

            if (_currentPressedNode != null)
            {
                _currentPressedNode.IsPressed = false;
                _currentPressedNode = null;
            }

            if (target != null)
                DispatchPointer(target, FluentPointerEventKind.Canceled, _lastPointerScene, MouseButtons.None, isOver: false);

            // Suelta la captura que tomó el motor para el arrastre del nodo.
            if (_pointerCapturedByNode)
            {
                _pointerCapturedByNode = false;
                if (Capture) Capture = false;
            }
        }

        protected override void OnEnabledChanged(EventArgs e)
        {
            if (!Enabled) CancelPointer();
            base.OnEnabledChanged(e);
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);

            // La captura se perdió con el botón todavía pulsado (Alt+Tab, otra
            // ventana, dispositivo desconectado): el gesto ya no puede
            // completarse y el handler recibe Canceled.
            if (_pointerCapturedByNode && !Capture && _pointerPressedNode != null)
                CancelPointer();
        }
    }
}
