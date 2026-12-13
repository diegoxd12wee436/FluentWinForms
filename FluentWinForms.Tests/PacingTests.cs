using System;
using FluentWinForms.Core;
using Xunit;

// AnimationManager tiene estado estático: los tests no deben pisarse entre sí.
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace FluentWinForms.Tests
{
    /// <summary>
    /// Contrato de pacing: el objetivo es que el motor nunca invente un ritmo,
    /// que un Mode manual mande y que reactivar el automático vuelva a detectar
    /// el refresco real del monitor.
    /// </summary>
    public sealed class PacingTests : IDisposable
    {
        public PacingTests()
        {
            AnimationManager.AutoRefreshEnabled = true;
        }

        public void Dispose()
        {
            AnimationManager.AutoRefreshEnabled = true;
        }

        [Fact]
        public void AutoModeReportsUnlockedAndAPlausibleRate()
        {
            Assert.Equal(AnimationManager.FpsMode.Unlocked, AnimationManager.Mode);
            Assert.InRange(AnimationManager.RefreshRateHz, 1, 500);
            Assert.InRange(AnimationManager.RefreshRateExactHz, 1.0, 500.0);
        }

        [Fact]
        public void ManualSixtyIsAppliedExactly()
        {
            AnimationManager.Mode = AnimationManager.FpsMode.Fps60;

            Assert.Equal(60, AnimationManager.RefreshRateHz);
            Assert.Equal(60.0, AnimationManager.RefreshRateExactHz, 3);
            Assert.Equal(AnimationManager.FpsMode.Fps60, AnimationManager.Mode);
            Assert.False(AnimationManager.AutoRefreshEnabled);
        }

        [Fact]
        public void ManualOneTwentyIsAppliedExactly()
        {
            AnimationManager.Mode = AnimationManager.FpsMode.Fps120;

            Assert.Equal(120, AnimationManager.RefreshRateHz);
            Assert.Equal(AnimationManager.FpsMode.Fps120, AnimationManager.Mode);
            Assert.False(AnimationManager.AutoRefreshEnabled);
        }

        [Fact]
        public void ReenablingAutoRestoresDetection()
        {
            AnimationManager.Mode = AnimationManager.FpsMode.Fps60;

            AnimationManager.AutoRefreshEnabled = true;

            Assert.Equal(AnimationManager.FpsMode.Unlocked, AnimationManager.Mode);
            Assert.InRange(AnimationManager.RefreshRateHz, 1, 500);
        }

        [Fact]
        public void AssigningTheCurrentModeInAutoIsANoOp()
        {
            AnimationManager.FpsMode current = AnimationManager.Mode;

            AnimationManager.Mode = current;

            Assert.True(AnimationManager.AutoRefreshEnabled);
            Assert.Equal(AnimationManager.FpsMode.Unlocked, AnimationManager.Mode);
            Assert.InRange(AnimationManager.RefreshRateHz, 1, 500);
        }

        [Fact]
        public void UnlockedRequiresDisablingAutoFirst()
        {
            AnimationManager.AutoRefreshEnabled = false;

            AnimationManager.Mode = AnimationManager.FpsMode.Unlocked;

            Assert.Equal(0, AnimationManager.RefreshRateHz);
            Assert.Equal(AnimationManager.FpsMode.Unlocked, AnimationManager.Mode);
        }

        [Fact]
        public void UndefinedModeThrows()
        {
            Assert.Throws<ArgumentOutOfRangeException>(
                () => AnimationManager.Mode = (AnimationManager.FpsMode)77);
        }
    }
}
