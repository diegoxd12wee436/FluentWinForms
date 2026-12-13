using FluentWinForms.Core;
using System;
using Xunit;

namespace FluentWinForms.Tests
{
    /// <summary>
    /// El detector es P/Invoke puro: nunca debe lanzar y, si detecta, debe
    /// devolver una tasa plausible (el motor rechaza 0/1 Hz y valores absurdos).
    /// </summary>
    public sealed class RefreshRateDetectorTests
    {
        [Fact]
        public void PrimaryDeviceReturnsPlausibleRateOrFailsCleanly()
        {
            bool detected = RefreshRateDetector.TryDetectDevice(null, out int hz);

            if (detected)
                Assert.InRange(hz, 24, 500);
            else
                Assert.Equal(0, hz);
        }

        [Fact]
        public void UnknownDeviceFailsWithoutThrowing()
        {
            bool detected = RefreshRateDetector.TryDetectDevice(
                @"\\.\DISPLAY_DOES_NOT_EXIST", out int hz);

            Assert.False(detected);
            Assert.Equal(0, hz);
        }

        [Fact]
        public void ExactRateIsCoherentWithTheIntegerFallback()
        {
            bool exact = RefreshRateDetector.TryDetectDeviceExact(null, out double hz);
            bool integer = RefreshRateDetector.TryDetectDevice(null, out int integerHz);

            if (exact) Assert.InRange(hz, 23.5, 500.5);
            if (exact && integer) Assert.InRange(Math.Abs(hz - integerHz), 0.0, 1.0);
        }
    }
}
