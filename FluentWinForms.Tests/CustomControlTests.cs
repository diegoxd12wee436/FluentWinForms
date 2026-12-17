#nullable enable
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Reflection;
using System.Windows.Forms;
using FluentWinForms.Core;
using FluentWinForms.Custom_Controls;
using FluentWinForms.Samples;
using SkiaSharp;
using Xunit;

namespace FluentWinForms.Tests
{
    /// <summary>
    /// API de controles propios: dibujo, hit-test con predicado y despacho de
    /// puntero con captura. Los eventos se inyectan llamando directamente a
    /// los OnMouse* del control, sin depender de un bucle de mensajes.
    /// </summary>
    public sealed class CustomControlTests
    {
        private sealed class ProbeControl : ModernControlBase
        {
            public ProbeControl()
            {
                Size = new Size(200, 100);
            }

            // Sin Skia en tests: el motor pinta igual, pero no hace falta HWND.
            protected override void OnPaint(PaintEventArgs e) { }

            public void SendMove(Point p) => OnMouseMove(new MouseEventArgs(MouseButtons.None, 0, p.X, p.Y, 0));
            public void Down(Point p) => OnMouseDown(new MouseEventArgs(MouseButtons.Left, 1, p.X, p.Y, 0));
            public void Up(Point p) => OnMouseUp(new MouseEventArgs(MouseButtons.Left, 1, p.X, p.Y, 0));

            public void RenderTree(SKCanvas canvas)
            {
                var method = typeof(ModernControlBase).GetMethod(
                    "RenderNodeTree", BindingFlags.NonPublic | BindingFlags.Instance);
                Assert.NotNull(method);
                method!.Invoke(this, new object[] { canvas, VisualNode! });
            }
        }

        private static RenderNode Node(float x, float y, float w, float h)
            => new RenderNode { Layout = new RectangleF(x, y, w, h) };

        private static List<FluentPointerEventKind> Capture(RenderNode node, Action<FluentPointerEvent>? extra = null)
        {
            var kinds = new List<FluentPointerEventKind>();
            node.PointerHandler = e =>
            {
                kinds.Add(e.Kind);
                extra?.Invoke(e);
            };
            return kinds;
        }

        [Fact]
        public void BuilderWritesCustomHooks()
        {
            var element = FluentElement.Design("custom")
                .Draw(_ => { })
                .HitTest(_ => true)
                .OnPointer(_ => { })
                .Apply();

            var node = element.VisualNode!;
            Assert.NotNull(node.DrawAction);
            Assert.NotNull(node.HitTestPredicate);
            Assert.NotNull(node.PointerHandler);
            Assert.True(element.Name == "custom");
        }

        [Fact]
        public void HitTestPredicateExcludesPointsOutsideTheShape()
        {
            using var control = new ProbeControl();
            var root = Node(0, 0, 200, 100);
            var kinds = Capture(root);
            root.HitTestPredicate = p => p.X < 50; // solo la mitad izquierda

            control.VisualNode = root;

            control.SendMove(new Point(120, 50));
            Assert.Empty(kinds);

            control.Down(new Point(120, 50));
            Assert.DoesNotContain(FluentPointerEventKind.Pressed, kinds);

            control.SendMove(new Point(25, 50));
            Assert.Contains(FluentPointerEventKind.Entered, kinds);
        }

        [Fact]
        public void PointerEventsArriveInOrderWithPositionInDips()
        {
            using var control = new ProbeControl();
            var root = Node(0, 0, 200, 100);
            var kinds = Capture(root);
            FluentPointerEvent? pressed = null;
            root.PointerHandler = e =>
            {
                kinds.Add(e.Kind);
                if (e.Kind == FluentPointerEventKind.Pressed) pressed = e;
            };

            control.VisualNode = root;

            control.Down(new Point(20, 30));
            control.SendMove(new Point(40, 30));
            control.Up(new Point(40, 30));

            Assert.Equal(
                new[]
                {
                    FluentPointerEventKind.Pressed,
                    FluentPointerEventKind.Moved,
                    FluentPointerEventKind.Released
                },
                kinds);

            Assert.NotNull(pressed);
            Assert.Equal(20f, pressed!.Position.X);
            Assert.Equal(30f, pressed.Position.Y);
            Assert.Equal(200f, pressed.Size.Width);
        }

        [Fact]
        public void CaptureKeepsDeliveringOutsideTheControl()
        {
            using var control = new ProbeControl();
            var root = Node(0, 0, 200, 100);
            var kinds = Capture(root);
            control.VisualNode = root;

            control.Down(new Point(20, 20));
            control.SendMove(new Point(900, 900));

            // Con captura, el nodo presionado sigue recibiendo Moved aunque el
            // puntero esté fuera del control.
            Assert.Contains(FluentPointerEventKind.Moved, kinds);
            Assert.True(kinds.LastIndexOf(FluentPointerEventKind.Moved) > kinds.IndexOf(FluentPointerEventKind.Pressed));

            control.Up(new Point(900, 900));
            Assert.Contains(FluentPointerEventKind.Released, kinds);
        }

        [Fact]
        public void HandledSuppressesClickAfterDrag()
        {
            using var control = new ProbeControl();
            var root = Node(0, 0, 200, 100);
            int clicks = 0;
            root.OnClickAction = _ => clicks++;

            root.PointerHandler = e =>
            {
                if (e.Kind == FluentPointerEventKind.Released)
                    e.Handled = true;
            };

            control.VisualNode = root;

            control.Down(new Point(20, 20));
            control.Up(new Point(20, 20));

            Assert.Equal(0, clicks);
        }

        [Fact]
        public void ClickStillWorksWithoutHandled()
        {
            using var control = new ProbeControl();
            var root = Node(0, 0, 200, 100);
            int clicks = 0;
            root.OnClickAction = _ => clicks++;

            control.VisualNode = root;

            control.Down(new Point(20, 20));
            control.Up(new Point(20, 20));

            Assert.Equal(1, clicks);
        }

        [Fact]
        public void DisablingTheControlCancelsThePointer()
        {
            using var control = new ProbeControl();
            var root = Node(0, 0, 200, 100);
            var kinds = Capture(root);
            control.VisualNode = root;

            control.Down(new Point(20, 20));
            control.Enabled = false;

            Assert.Contains(FluentPointerEventKind.Canceled, kinds);
        }

        [Fact]
        public void HidingTheControlCancelsThePointer()
        {
            using var control = new ProbeControl();
            var root = Node(0, 0, 200, 100);
            var kinds = Capture(root);
            control.VisualNode = root;

            control.Down(new Point(20, 20));
            control.Visible = false;

            Assert.Contains(FluentPointerEventKind.Canceled, kinds);
        }

        [Fact]
        public void PointerBubblesToNearestAncestorWithHandler()
        {
            using var control = new ProbeControl();
            var root = Node(0, 0, 200, 100);
            var kinds = new List<FluentPointerEventKind>();
            FluentPointerEvent? pressed = null;
            root.PointerHandler = e =>
            {
                kinds.Add(e.Kind);
                if (e.Kind == FluentPointerEventKind.Pressed) pressed = e;
            };

            var child = Node(10, 10, 50, 50);
            root.Children.Add(child);
            control.VisualNode = root;

            control.Down(new Point(20, 20));

            Assert.Contains(FluentPointerEventKind.Pressed, kinds);
            Assert.NotNull(pressed);
            // Coordenadas locales al nodo que recibe (el padre), no al hijo.
            Assert.Equal(20f, pressed!.Position.X);
            Assert.Equal(20f, pressed.Position.Y);
        }

        [Fact]
        public void DrawContextWorksInDipsAndPaintsPixels()
        {
            using var surface = SKSurface.Create(new SKImageInfo(100, 100));
            var canvas = surface.Canvas;
            canvas.Clear(SKColors.Transparent);

            var ctx = new FluentDrawContext(canvas, widthPhysical: 200, heightPhysical: 100,
                density: 2f, isHovered: true, isPressed: false, isFocused: false, isEnabled: true);

            Assert.Equal(100f, ctx.Width);
            Assert.Equal(50f, ctx.Height);
            Assert.Equal(20f, ctx.Px(10f));

            ctx.Rectangle(0, 0, 25, 25, "#FF0000");
            canvas.Flush();

            using var image = surface.Snapshot();
            using var bitmap = SKBitmap.FromImage(image);

            Assert.NotEqual(0, bitmap.GetPixel(10, 10).Alpha);
            Assert.Equal(0, bitmap.GetPixel(60, 60).Alpha);
        }

        [Fact]
        public void DrawActionIsInvokedByTheRenderTree()
        {
            using var control = new ProbeControl();
            var root = Node(0, 0, 200, 100);
            int calls = 0;
            root.DrawAction = ctx =>
            {
                calls++;
                ctx.Circle(50, 50, 10, "#00FF00");
            };

            control.VisualNode = root;

            using var surface = SKSurface.Create(new SKImageInfo(200, 100));
            surface.Canvas.Clear(SKColors.Transparent);
            control.RenderTree(surface.Canvas);
            surface.Canvas.Flush();

            Assert.Equal(1, calls);

            using var image = surface.Snapshot();
            using var bitmap = SKBitmap.FromImage(image);
            Assert.NotEqual(0, bitmap.GetPixel(50, 50).Alpha);
        }

        [Fact]
        public void GaugeControlClampsValueToItsRange()
        {
            using var gauge = new GaugeControl { Minimum = 0f, Maximum = 100f, Step = 10f };
            gauge.Value = 120f;
            Assert.Equal(100f, gauge.Value);

            gauge.Value = -5f;
            Assert.Equal(0f, gauge.Value);
        }

        [Fact]
        public void DragCaptureIsTakenOnlyForNodesWithHandler()
        {
            using var control = new ProbeControl();
            var root = Node(0, 0, 200, 100);
            Capture(root);
            control.VisualNode = root;

            control.Down(new Point(20, 20));
            Assert.True(control.Capture, "un nodo con handler captura el ratón al presionar");

            control.Up(new Point(20, 20));
            Assert.False(control.Capture, "la captura se suelta al terminar el gesto");
        }

        [Fact]
        public void ReleasingOutsideDeliversExitedAfterReleased()
        {
            using var control = new ProbeControl();
            var root = Node(0, 0, 200, 100);
            var kinds = Capture(root);
            control.VisualNode = root;

            control.Down(new Point(20, 20));
            control.SendMove(new Point(900, 900));
            control.Up(new Point(900, 900));

            Assert.Equal(FluentPointerEventKind.Released, kinds[^2]);
            Assert.Equal(FluentPointerEventKind.Exited, kinds[^1]);
        }

        [Fact]
        public void StrictColorParserRejectsInvalidHex()
        {
            Assert.Throws<FormatException>(() => FluentDrawContext.Parse("#GGGGGG"));
            Assert.Throws<FormatException>(() => FluentDrawContext.Parse("#12345"));
            Assert.Throws<FormatException>(() => FluentDrawContext.Parse(""));

            var color = FluentDrawContext.Parse("#80FF0000");
            Assert.Equal(0x80, color.Alpha);
            Assert.Equal(0xFF, color.Red);
            Assert.Equal(0x00, color.Green);

            // La caché por hilo no puede tapar la validación.
            Assert.Throws<FormatException>(() => FluentDrawContext.Parse("#GGGGGG"));
            Assert.Equal(color, FluentDrawContext.Parse("#80FF0000"));
        }
    }
}
