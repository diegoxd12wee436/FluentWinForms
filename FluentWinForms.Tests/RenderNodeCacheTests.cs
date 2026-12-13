using FluentWinForms.Core;
using SkiaSharp;
using Xunit;

namespace FluentWinForms.Tests
{
    /// <summary>
    /// El nodo libera recursos nativos al salir del árbol. La liberación debe
    /// ser idempotente: un doble Release no puede lanzar ni tocar un recurso
    /// ya dispuesto.
    /// </summary>
    public sealed class RenderNodeCacheTests
    {
        [Fact]
        public void ReleasingCachesTwiceIsIdempotent()
        {
            var node = new RenderNode();
            node._cachedShadowImage = SKImage.Create(new SKImageInfo(1, 1));
            node._cachedShadowFilter = SKImageFilter.CreateBlur(1f, 1f);
            node._cachedShadowPaint = new SKPaint();
            node._cachedShadowTintFilter = SKColorFilter.CreateBlendMode(
                new SKColor(0, 0, 0, 128), SKBlendMode.SrcIn);

            node.ReleaseReconstructibleCaches();
            node.ReleaseReconstructibleCaches();

            Assert.Null(node._cachedShadowImage);
            Assert.Null(node._cachedShadowFilter);
            Assert.Null(node._cachedShadowPaint);
            Assert.Null(node._cachedShadowTintFilter);
        }

        [Fact]
        public void ExceptSubtreeKeepsItsCaches()
        {
            var root = new RenderNode();
            var child = new RenderNode();
            root.Children.Add(child);
            child._cachedShadowImage = SKImage.Create(new SKImageInfo(1, 1));

            root.ReleaseReconstructibleCaches(except: child);

            Assert.NotNull(child._cachedShadowImage);
            child._cachedShadowImage.Dispose();
        }
    }
}
