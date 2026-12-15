using System.Threading;
using FluentWinForms.Core;
using FluentWinForms.Custom_Controls;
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

        /// <summary>
        /// Regresión: un Stop que coincide con un Register no puede dejar el
        /// motor apagado con suscriptores vivos (animación congelada). Stop
        /// reactiva el motor si al terminar el Join hay suscriptores.
        /// </summary>
        [Fact]
        public void StopWithSubscribersRestartsTheEngine()
        {
            using var control = new FluentElement();

            try
            {
                AnimationManager.Register(control);
                Assert.True(SpinWait.SpinUntil(() => AnimationManager.IsRunning, 2000));

                AnimationManager.Stop();

                Assert.True(SpinWait.SpinUntil(() => AnimationManager.IsRunning, 2000));
            }
            finally
            {
                AnimationManager.Shutdown();
                Assert.True(SpinWait.SpinUntil(() => !AnimationManager.IsRunning, 2000));
            }
        }

        /// <summary>
        /// Fuerza el interleaving real: un hilo apaga el motor en bucle
        /// mientras el hilo de test vuelve a registrar el control. Al final
        /// debe quedar un único suscriptor y el motor encendido.
        /// </summary>
        [Fact]
        public void ConcurrentStopAndRegisterDoNotLeaveTheEngineOff()
        {
            using var control = new FluentElement();

            try
            {
                AnimationManager.Register(control);

                var stopper = new Thread(() =>
                {
                    for (int i = 0; i < 100; i++)
                    {
                        AnimationManager.Stop();
                        Thread.Yield();
                    }
                });

                stopper.Start();
                for (int i = 0; i < 100; i++)
                {
                    AnimationManager.Register(control);
                    Thread.Yield();
                }
                stopper.Join();

                Assert.True(SpinWait.SpinUntil(() => AnimationManager.IsRunning, 3000));
                Assert.Equal(1, AnimationManager.SubscriberCount);
            }
            finally
            {
                AnimationManager.Shutdown();
                Assert.True(SpinWait.SpinUntil(() => !AnimationManager.IsRunning, 3000));
            }
        }
    }
}
