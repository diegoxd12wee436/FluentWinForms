using FluentWinForms.Core;
using Xunit;

namespace FluentWinForms.Tests
{
    /// <summary>
    /// Cuantización del tinte de sombra: reduce la creación del filtro nativo
    /// sin matar tintes casi transparentes ni aclarar negros.
    /// </summary>
    public sealed class ShadowTintTests
    {
        [Theory]
        [InlineData((byte)0, (byte)0)]
        [InlineData((byte)1, (byte)8)]
        [InlineData((byte)3, (byte)8)]
        [InlineData((byte)4, (byte)8)]
        [InlineData((byte)8, (byte)8)]
        [InlineData((byte)12, (byte)16)]
        [InlineData((byte)255, (byte)255)]
        public void AlphaNeverCollapsesToZero(byte input, byte expected)
        {
            Assert.Equal(expected, ModernControlBase.QuantizeTintAlpha(input));
        }

        [Theory]
        [InlineData((byte)0, (byte)0)]
        [InlineData((byte)1, (byte)0)]
        [InlineData((byte)7, (byte)8)]
        [InlineData((byte)12, (byte)16)]
        [InlineData((byte)255, (byte)255)]
        public void RgbKeepsNearBlackDark(byte input, byte expected)
        {
            Assert.Equal(expected, ModernControlBase.QuantizeTintChannel(input));
        }
    }
}
