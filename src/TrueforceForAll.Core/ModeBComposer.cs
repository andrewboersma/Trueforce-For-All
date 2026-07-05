// Mode B force composition — the per-axle layer on top of SatForceModel
// (phase 4 of docs/haptic-engine-plan.md). SatForceModel stays a pure
// front-axle SAT curve; this composes the two feel terms the first wheel
// tests showed it lacks:
//
//  * Cornering weight: real steering torque is dominated by front lateral
//    force, so weight must build with lateral g — a 0.9 g sweeper is heavy,
//    a 0.3 g hairpin is light, even at identical grip utilization. Applied
//    as a multiplier on the SAT term so the peak-and-drop shape (lightness
//    past the limit) is preserved, just scaled.
//
//  * Slide counter-force: with front-only utilization, rear breakaway is
//    invisible — the front keeps grip, u stays low, the wheel stays limp
//    exactly when it should pull hard toward the counter-steer. The rear's
//    utilization EXCESS over the front gates an additive torque in the
//    front-slip direction (the sign-verified counter-steer direction).
//    Gating on the excess (not raw rear slip) keeps straight-line
//    wheelspin quiet: a burnout spikes rear slip but dir ~ 0 and the
//    trail ramp is low.
//
// Pure math, no state — smoothing of every input lives at the integration
// layer ("smooth the inputs, not the force"). Returns a signed normalized
// force in [-1, 1].

using System;

namespace TrueforceForAll.Core
{
    public static class ModeBComposer
    {
        /// <summary>Lateral g beyond which the cornering-weight multiplier
        /// stops growing (road cars rarely exceed ~1.5 g; caps runaway on
        /// kerb spikes).</summary>
        public const double LatGCap = 1.5;

        /// <summary>Rear-over-front utilization excess treated as a full
        /// slide; excess beyond this adds no more counter torque.</summary>
        public const double OverCap = 1.0;

        /// <summary>Compose the final Mode B force from the front-axle SAT
        /// term plus the per-axle feel terms.
        /// <paramref name="satSigned"/>: SatForceModel output × direction, [-1, 1].
        /// <paramref name="dir"/>: smooth signed direction blend, [-1, 1].
        /// <paramref name="uFront"/>/<paramref name="uRear"/>: axle grip utilizations (≥ 0).
        /// <paramref name="latG"/>: |lateral acceleration| in g (≥ 0).
        /// <paramref name="latGain"/>: cornering-weight gain (0 = off).
        /// <paramref name="counterGain"/>: slide counter-force gain (0 = off).
        /// <paramref name="trail01"/>: speed trail ramp, 0 parked → 1 at speed.</summary>
        public static double Compose(
            double satSigned, double dir,
            double uFront, double uRear,
            double latG, double latGain,
            double counterGain, double trail01)
        {
            double latMult = 1.0 + Math.Max(0.0, latGain) * Math.Min(Math.Max(latG, 0.0), LatGCap);

            double over = Math.Max(0.0, uRear - uFront);
            double counter = Math.Max(0.0, counterGain)
                           * Math.Min(over, OverCap)
                           * dir
                           * Math.Min(Math.Max(trail01, 0.0), 1.0);

            double f = satSigned * latMult + counter;
            return Math.Min(1.0, Math.Max(-1.0, f));
        }
    }
}
