using System.Threading;
using FluentWinForms.Core;
using Xunit;

namespace FluentWinForms.Tests
{
    /// <summary>
    /// Start/Stop deben ser idempotentes y no dejar un hilo vivo: el motor
    /// apaga el bucle solo cuando no quedan suscriptores y un Stop repetido
    /// no puede resucitarlo.
    /// </summary>
    public sealed class LifecycleTests
    {
        [Fact]
        public void StartAndStopAreSafeWithoutSubscribers()
        {
            AnimationManager.Start();
            Assert.True(SpinWait.SpinUntil(() => !AnimationManager.IsRunning, 2000));

            AnimationManager.Start();
            Assert.True(SpinWait.SpinUntil(() => !AnimationManager.IsRunning, 2000));

            AnimationManager.Stop();
            AnimationManager.Stop();

            Assert.False(AnimationManager.IsRunning);
        }
    }
}
