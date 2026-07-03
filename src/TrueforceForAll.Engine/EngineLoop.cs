// The engine's render tick, extracted from TrueforcePlugin.ProducerLoop in
// phase 0c of docs/haptic-engine-plan.md. One RunOneTick = one ducking
// arbitration + one 4-sample mixer render + silence floor + push to the sink.
//
// In production the plugin's producer thread calls RunOneTick in a loop and
// the sink is TrueforceDevice.PushFloats, whose ring back-pressure paces the
// loop to exactly 1 kHz (4 samples/ms at the 4 kHz stream rate). In the
// harness the sink is a capture buffer and the loop is driven by a for-loop
// on virtual time — same code path, deterministic.
//
// Phase 1 grows this class into the real engine clock (frame queue, jitter
// buffer, resampler, 500 Hz effect ticking); phase 0c is the move-only home.

using System;

namespace TrueforceForAll.Core
{
    /// <summary>Where rendered samples go. TrueforceDevice in production
    /// (adapter in the plugin), a capture buffer in the harness.</summary>
    public interface ISampleSink
    {
        /// <summary>Consume <paramref name="count"/> samples. May block (the
        /// device ring's back-pressure is what paces the production loop).</summary>
        void Push(float[] samples, int count);
    }

    public sealed class EngineLoop
    {
        /// <summary>Samples per tick. 4 samples at the 4 kHz stream rate =
        /// one 1 ms device packet per tick.</summary>
        public const int BatchSamples = 4;

        // Float-space silence floor. Samples with |v| < this are zeroed so the
        // u16 conversion produces exactly 0x8000 — TrueforceDevice's silence
        // detection requires exact-center samples to choose the keepalive
        // packet shape. ~3e-4 corresponds to ±10 LSB out of 32767, well below
        // any perceptible content but above floating-point noise.
        public const float SilenceFloor = 3e-4f;

        private readonly Mixer _mixer;
        private readonly DuckingController _ducking;   // may be null (bare rigs)
        private readonly ISampleSink _sink;

        public EngineLoop(Mixer mixer, DuckingController ducking, ISampleSink sink)
        {
            _mixer   = mixer ?? throw new ArgumentNullException(nameof(mixer));
            _ducking = ducking;
            _sink    = sink ?? throw new ArgumentNullException(nameof(sink));
        }

        /// <summary>One engine tick: ducking → render → silence floor → push.
        /// <paramref name="buf"/> is caller-owned scratch (≥ BatchSamples) so
        /// the production loop keeps its single long-lived buffer. Exceptions
        /// from ducking/render are contained: the batch is cleared and pushed
        /// as silence so one bad frame can't kill the stream (the caller owns
        /// logging policy via <paramref name="onRenderError"/>). Exceptions
        /// from the sink propagate — the production loop treats a dead device
        /// as its shutdown signal.</summary>
        public void RunOneTick(float[] buf, float duckDepth, float duckAttackMs, float duckReleaseMs,
                               Action<Exception> onRenderError = null)
        {
            try
            {
                _ducking?.Update(duckDepth, duckAttackMs, duckReleaseMs);
                _mixer.Render(buf, BatchSamples);
                for (int i = 0; i < BatchSamples; i++)
                {
                    float v = buf[i];
                    if (v < SilenceFloor && v > -SilenceFloor) buf[i] = 0f;
                }
            }
            catch (Exception ex)
            {
                onRenderError?.Invoke(ex);
                Array.Clear(buf, 0, BatchSamples);
            }

            _sink.Push(buf, BatchSamples);
        }
    }
}
