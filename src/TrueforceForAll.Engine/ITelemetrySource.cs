// Telemetry source abstraction. Effects consume TelemetryFrame instead of
// SimHub's GameData so we can swap in a higher-rate source (game native
// shared memory, UDP, etc.) without touching effect code.
//
// The default fallback is SimHubTelemetrySource (lives in the Plugin
// assembly because it depends on GameReaderCommon). Per-game enhanced
// sources live alongside it and are selected by the plugin on game change.
//
// Threading: OnFrame fires on whichever thread the source polls on
// (SimHub's data tick for the SimHub source, a dedicated MMF thread for
// AC, etc.). Effects already tolerate cross-thread state mutation
// primitive double/float reads/writes are atomic on 64-bit .NET and the
// producer thread reads those fields with eventual-consistency semantics.

using System;
using System.Diagnostics;

namespace TrueforceForAll.Core
{
    public interface ITelemetrySource : IDisposable
    {
        /// <summary>Display name for UI / logs (e.g., "SimHub", "Assetto Corsa native").</summary>
        string Name { get; }

        /// <summary>True when the source is sampling at native physics rate
        /// (game shared memory / UDP). False for the SimHub fallback.
        /// Drives the "Enhanced Effects" badge in the UI.</summary>
        bool IsEnhanced { get; }

        /// <summary>True between Start() and Stop().</summary>
        bool IsRunning { get; }

        /// <summary>True when this source populates TelemetryFrame.NumCylinders
        /// each frame (Forza UDP today). Lets the plugin set EnginePulseEffect's
        /// AutoCylinderSource = "telemetry" eagerly on car change rather than
        /// waiting for the first frame to arrive, eliminating the brief null
        /// window between "car-change cleared the field" and "first telemetry
        /// frame populated it." False for sources that don't expose cyl
        /// (AC shared memory, SimHub fallback for most games).</summary>
        bool ProvidesNumCylinders { get; }

        /// <summary>Live measured frame rate based on inter-frame timing.
        /// Returns 0 when the source is idle (no frame in the last second).</summary>
        double MeasuredHz { get; }

        /// <summary>Milliseconds since the last emitted frame, or
        /// PositiveInfinity before the first frame. Detects telemetry that has
        /// actually stopped (pause / fast-travel / menu) with a tighter
        /// threshold than MeasuredHz's 1 s idle timeout. Forza freezes its
        /// IsRaceOn flag at the last value when it stops sending UDP, so
        /// IsSessionActive alone can't see a fast-travel pause; this can.</summary>
        double MsSinceLastFrame { get; }

        /// <summary>True when the game is in a state where force feedback should
        /// be flowing (on track / car live), vs menus, loading, replays, or
        /// pause. Drives the FFB-tap self-heal escalation so it only fires when
        /// FFB is genuinely expected. The base class infers this from physics
        /// (engine running / moving / pedal input) so it works for ANY game via
        /// the SimHub fallback; sources with an authoritative session flag
        /// (Forza IsRaceOn) override it.</summary>
        bool IsSessionActive { get; }

        /// <summary>True when IsSessionActive comes from the game's own
        /// pause/session flag (e.g. Forza IsRaceOn) rather than the physics
        /// proxy. The FFB pass-through uses this to release the wheel during a
        /// pause: it can only trust a !IsSessionActive reading to mean "paused"
        /// when the signal is authoritative, since the proxy also reads false at
        /// a legitimate standstill. False on the base class.</summary>
        bool HasAuthoritativeSessionState { get; }

        /// <summary>Subscribed by the plugin to fan out to effects. Set before
        /// Start(). Invoked on the source's polling thread.</summary>
        Action<TelemetryFrame> OnFrame { get; set; }

        void Start();
        void Stop();
    }

    /// <summary>Per-tire value quad (FL/FR/RL/RR). Non-nullable doubles;
    /// validity is group-level (per game these channels are all-or-nothing,
    /// never per-corner) via TelemetryFrame.HasTireQuads today and the
    /// capability flags once the CTM grows them. Rollup helpers live here so
    /// effects and the capture log never re-derive them inconsistently.</summary>
    public struct TireQuad
    {
        public double FL, FR, RL, RR;

        public double FrontAvg => (FL + FR) * 0.5;
        public double RearAvg  => (RL + RR) * 0.5;

        public double MaxAbs
        {
            get
            {
                double f = Math.Max(Math.Abs(FL), Math.Abs(FR));
                double r = Math.Max(Math.Abs(RL), Math.Abs(RR));
                return Math.Max(f, r);
            }
        }

        /// <summary>0=FL, 1=FR, 2=RL, 3=RR, matching Forza / AC array order.</summary>
        public double this[int i]
        {
            get
            {
                switch (i)
                {
                    case 0: return FL;
                    case 1: return FR;
                    case 2: return RL;
                    case 3: return RR;
                    default: throw new ArgumentOutOfRangeException(nameof(i));
                }
            }
        }

        public static TireQuad Of(double fl, double fr, double rl, double rr)
            => new TireQuad { FL = fl, FR = fr, RL = rl, RR = rr };
    }

    /// <summary>Snapshot of the physics-rate signals every effect consumes.
    /// Sources translate from their native data shape into this struct and
    /// emit one per native-source tick.</summary>
    public struct TelemetryFrame
    {
        // ---- Engine ----
        public double Rpms;
        public double MaxRpm;
        /// <summary>Throttle pedal, normalized 0..1.</summary>
        public double Throttle01;

        // ---- Motion ----
        public double SpeedKmh;
        /// <summary>Vertical acceleration in m/s². Null when source doesn't surface it.</summary>
        public double? AccelerationHeave;
        /// <summary>Lateral acceleration in m/s². Null when source doesn't surface it.</summary>
        public double? AccelerationSway;
        /// <summary>Longitudinal acceleration in m/s². Positive = forward.
        /// Null when source doesn't surface it. Drives the head-on / rear-end
        /// branch of CollisionEffect's spike detection, frontal impacts
        /// register here, not in sway/heave.</summary>
        public double? AccelerationSurge;
        /// <summary>Yaw rate in deg/s. Null when source doesn't surface it.</summary>
        public double? YawRateDegPerSec;

        /// <summary>Steering input normalized to roughly [-1, 1]: 0 = centered,
        /// -1 / +1 = full lock either way (may slightly exceed on countersteer).
        /// Sign convention is the source's, not the wheel's. Only the enhanced
        /// sources that read it natively populate this (AC's physics page
        /// today); the universal SimHub fallback leaves it null because
        /// StatusDataBase exposes no universal steering field. Consumed by the
        /// stationary-spring FFB floor, which no-ops when this is null.</summary>
        public double? SteeringAngle;

        // ---- Driveline ----
        /// <summary>"R", "N", "1", "2", …, string convention matches SimHub's
        /// StatusDataBase.Gear so existing effect code compares unchanged.</summary>
        public string Gear;
        /// <summary>0 = ABS not active, &gt;0 = active. Edge transitions drive AbsClick PerTick mode.</summary>
        public int AbsActive;

        /// <summary>0 = pit limiter off, &gt;0 = engaged. Drives PitLimiterEffect's
        /// pulse train. Universal across sims, almost every racing game with
        /// pit lanes exposes this. Null when the source can't read it.</summary>
        public int? PitLimiterActive;

        /// <summary>0 = DRS not active, &gt;0 = wing open. F1-style sims only;
        /// null when the source can't read it (most non-F1 games).</summary>
        public int? DrsActive;

        /// <summary>0 = KERS / energy-recovery deployment off, &gt;0 = deploying.
        /// F1 / hybrid-era sims only; null otherwise.</summary>
        public int? KersActive;

        // ---- Tire grip ----
        /// <summary>Direct slip-ratio reading from a sim that exposes one
        /// (e.g. AC's wheelSlip[], Forza's TireCombinedSlip[]), max-abs across
        /// all four tires. ~0 = grip, &gt;0.05 = noticeable slip, &gt;0.5 =
        /// sliding hard. Null when the source can't measure slip directly
        /// TractionLossEffect falls back to its yaw-rate / RPM-derivative
        /// heuristic in that case.</summary>
        public double? WheelSlip;

        /// <summary>Front-axle slip angle in radians, signed (sign follows the
        /// slip direction), averaged across the front-left/right tires. Forza's
        /// TireSlipAngle[] (packet offset 164), front pair only. This is the
        /// primary input to a self-aligning-torque (SAT) steering-force model:
        /// |force| rises with slip angle, peaks near the tire's optimal angle,
        /// then falls as the front saturates, the cue that tells you the front
        /// is washing into understeer. Null when the source can't provide it
        /// (AC native today, SimHub fallback); 0 during the spawn settle window
        /// so a placement transient can't jolt the wheel through the model.</summary>
        public double? FrontSlipAngleRad;

        /// <summary>Front-axle suspension travel in meters, averaged across the
        /// front-left/right tires. Forza's SuspensionTravelMeters[] (packet
        /// offset 196), front pair only. A vertical-load proxy for the SAT
        /// model (more compression = more load on the contact patch = more
        /// steering force). Null when the source can't provide it; 0 during the
        /// spawn settle window.</summary>
        public double? FrontSuspTravelMeters;

        // ---- Per-tire quads (CTM growth, additive) ----
        /// <summary>True when the source populated the per-tire quads below.
        /// Group-level validity: sources that carry per-wheel data (Forza's
        /// sled block, AC's physics page) set it every live frame; the SimHub
        /// fallback never does. Interim marker until the CTM capability flags
        /// land; consumers must not read the quads when this is false.</summary>
        public bool HasTireQuads;

        /// <summary>Longitudinal slip ratio per tire, signed (+ = wheelspin,
        /// - = lockup). Forza TireSlipRatio[4] @84.</summary>
        public TireQuad TireSlipRatio;

        /// <summary>Slip angle per tire in radians, signed. Forza
        /// TireSlipAngle[4] @164. The front pair average is what
        /// FrontSlipAngleRad carries today.</summary>
        public TireQuad TireSlipAngleRad;

        /// <summary>Combined slip per tire (lateral+longitudinal magnitude,
        /// ~1.0 = at the limit in Forza's normalization, calibrated to grip
        /// utilization later). Forza TireCombinedSlip[4] @180. WheelSlip
        /// carries this quad's MaxAbs today.</summary>
        public TireQuad TireCombinedSlip;

        /// <summary>Suspension travel per wheel in meters (vertical-load
        /// proxy). Forza SuspensionTravelMeters[4] @196.</summary>
        public TireQuad SuspTravelM;

        /// <summary>Surface-rumble magnitude per wheel, [0..1]-ish. Forza
        /// SurfaceRumble[4] @148. SurfaceRumble (scalar) carries this quad's
        /// MaxAbs today.</summary>
        public TireQuad SurfaceRumbleQ;

        /// <summary>Wheel rotation speed per wheel in rad/s. Forza
        /// WheelRotationSpeed[4] @100. Feeds the rear rotation-pulse texture
        /// (frequency tracks wheel revs) and wheelspin/lock detection.</summary>
        public TireQuad WheelRotRadS;

        /// <summary>True when the car is off the ground (all wheels unloaded):
        /// Forza when suspension travel collapses to full droop on all four,
        /// AC when every wheel's vertical load reads ~0. Null when the source
        /// can't tell (the universal SimHub fallback has no wheel-load or
        /// suspension field). AirborneEffect reads this to duck the configured
        /// voices so jumps don't fire phantom slip / engine / road feedback.</summary>
        public bool? Airborne;

        /// <summary>1 = the game's traction control is actively intervening
        /// (cutting power because the wheels are slipping). 0 = TC not firing
        /// (or no TC system on this car). Used by TractionLossEffect's
        /// heuristic path as a confidence boost: when the game itself says
        /// the wheels are slipping, raise the slip estimate to a moderate
        /// floor even if the RPM/yaw heuristic didn't catch it. Only useful
        /// when WheelSlip is null (SimHub fallback), direct-slip sources
        /// already have ground truth.</summary>
        public int TcActive;

        // ---- Surface / road-feel (Forza-rich) ----
        /// <summary>Per-frame surface-rumble magnitude in [0..1], max-abs across
        /// all four tires. Forza's SurfaceRumble[] channel: a low-frequency
        /// vibration signal scaled by surface coarseness, the same one Turn 10's
        /// own Trueforce path uses inside Forza Motorsport. RoadBumpsEffect
        /// folds this in when present so dirt / gravel / asphalt textures
        /// drive haptic output even without strong vertical-accel transients.
        /// Null when the source doesn't surface it (AC, SimHub fallback).</summary>
        public double? SurfaceRumble;

        /// <summary>True if any wheel is currently on a rumble strip. Forza's
        /// WheelOnRumbleStrip[] booleans OR'd together. Drives an extra kerb
        /// pulse in RoadBumpsEffect on rising edge so curb hits feel
        /// percussive even when the surface-rumble channel is also active.</summary>
        public bool? OnRumbleStrip;

        // ---- Collision ----
        /// <summary>Normalized collision magnitude this frame. ~0 = no
        /// impact, 1.0 = moderate hit, 2.0+ = hard wreck. Source-defined
        /// scale: PC2 populates from mLastOpponentCollisionMagnitude
        /// directly; other sources derive from sudden lateral/vertical
        /// accel spikes in DispatchFrame's overlay step. Null when the
        /// source can't provide one (no accel data available). Effects
        /// fire on rising edge above their MinThreshold and scale
        /// amplitude by this value.</summary>
        public double? CollisionMagnitude;

        // ---- Engine config (auto-detected from telemetry) ----
        /// <summary>Cylinder count reported by the sim for the active car
        /// (Forza's NumCylinders). When non-null and the user has no per-car
        /// engine override, EnginePulseEffect uses this for firing-frequency
        /// instead of the user's globally-configured Cylinders setting.
        /// Null when the source doesn't expose it (AC, SimHub fallback).</summary>
        public int? NumCylinders;

        // ---- Rev / shift LEDs (SimHub-only) ----
        /// <summary>Rev-bar fill, 0..1, mapped over the meaningful idle→shift
        /// band the same way SimHub's dashboard rev bars are (from
        /// CarSettings_CurrentDisplayedRPMPercent). 0 on raw UDP sources that
        /// don't compute it; RpmLedController falls back to Rpms/MaxRpm then.</summary>
        public double RpmPercent;

        /// <summary>True when the sim says the shift point / redline has been
        /// reached (CarSettings_RPMRedLineReached). Drives the all-LED flash.
        /// False on sources that don't surface it.</summary>
        public bool RedlineReached;

        /// <summary>The car's redline / shift RPM when the game exposes one
        /// (SimHub's CarSettings_RedLineRPM, else per-gear redline), else the
        /// hard rev limit (MaxRpm). 0 when unknown. This is the most accurate
        /// reference for "near the limiter" haptics: a linear RPM value (unlike
        /// RpmPercent, which is a compressed LED-bar curve), so RevLimiterEffect
        /// thresholds against it and falls back to MaxRpm only where it's 0
        /// (e.g. Forza, whose UDP exposes no separate redline).</summary>
        public double RedlineRpm;

        // ---- CTM rollups (phase 2, stamped by CtmComposer) ----
        /// <summary>Front-axle grip utilization in combined-slip units
        /// (~1.0 = at the limit), LOAD-WEIGHTED across the pair: the tire
        /// carrying the cornering load dominates the reading instead of the
        /// unloaded inside tire diluting it. Null until CtmComposer ran on a
        /// frame with tire quads.</summary>
        public double? FrontGrip01;

        /// <summary>Rear-axle grip utilization, same convention.</summary>
        public double? RearGrip01;

        /// <summary>RearGrip01 - FrontGrip01. Positive = the rear is closer
        /// to (or further past) its limit than the front — the oversteer
        /// direction. Null when the rollups are null.</summary>
        public double? GripBalance;

        /// <summary>Edge events derived by EventDeriver from frame-to-frame
        /// transitions (breakaway, lockup, wheelspin, gear, kerb, airborne).
        /// None on sources/paths that don't run the deriver — check
        /// <see cref="Caps"/> for <see cref="SignalGroups.DerivedEvents"/> to
        /// tell that apart from "no edge this frame".</summary>
        public FrameEvents Events;

        /// <summary>Capability flags: which signal groups this frame actually
        /// carries (Native, inferred from field presence) and which engine
        /// stages ran on it (Derived, stamped by the stage). Stamped on the
        /// engine thread's CTM stage; None on paths that bypass it.</summary>
        public SignalGroups Caps;

        // ---- Diagnostics ----
        /// <summary>Stopwatch ticks at which the source captured this frame. Set by EmitFrame.</summary>
        public long CapturedAtTicks;
    }

    /// <summary>Frame-to-frame edge events (phase 2 EventDeriver). Start/End
    /// pairs are hysteresis-gated in the deriver so a value hovering at a
    /// threshold can't machine-gun events.</summary>
    [Flags]
    public enum FrameEvents
    {
        None                = 0,
        FrontBreakawayStart = 1 << 0,   // front axle crossed past its grip limit
        FrontBreakawayEnd   = 1 << 1,
        RearBreakawayStart  = 1 << 2,   // rear stepped out
        RearBreakawayEnd    = 1 << 3,
        LockupStart         = 1 << 4,   // braking slip ratio collapsed negative
        LockupEnd           = 1 << 5,
        WheelspinStart      = 1 << 6,   // drive-wheel slip ratio ran away positive
        WheelspinEnd        = 1 << 7,
        GearChanged         = 1 << 8,
        RumbleStripStart    = 1 << 9,
        RumbleStripEnd      = 1 << 10,
        AirborneStart       = 1 << 11,
        AirborneEnd         = 1 << 12,
    }

    /// <summary>CTM capability flags (phase 2). One bit per signal GROUP, so
    /// consumers ask "does this frame carry X" once instead of null-checking
    /// individual fields — and, for the Derived bits, so effects know whether
    /// an engine stage ran on this frame at all. That second question is the
    /// one null checks cannot answer: <c>Events == None</c> means either "no
    /// edge this frame" or "nobody derived events", and an effect that guesses
    /// wrong either misses every shift or double-triggers. Native bits are
    /// inferred from field presence (SignalCaps.InferNative); Derived bits are
    /// stamped by the stage that computed the data (CtmComposer, EngineLoop's
    /// deriver step).</summary>
    [Flags]
    public enum SignalGroups
    {
        None = 0,

        // ---- Native: measured by the telemetry source ----
        Gear        = 1 << 0,   // Gear string present
        Steering    = 1 << 1,   // SteeringAngle
        AccelG      = 1 << 2,   // surge / sway / heave, any of them
        SlipScalars = 1 << 3,   // WheelSlip / FrontSlipAngleRad
        TireQuads   = 1 << 4,   // per-tire quads (HasTireQuads)
        SurfaceFeel = 1 << 5,   // SurfaceRumble / OnRumbleStrip
        Airborne    = 1 << 6,
        Collision   = 1 << 7,   // CollisionMagnitude

        // ---- Derived: computed by engine stages, not the source ----
        AxleRollups   = 1 << 16,  // CtmComposer ran (FrontGrip01/RearGrip01/GripBalance)
        DerivedEvents = 1 << 17,  // EventDeriver ran (Events field is authoritative)
    }

    /// <summary>Stamps the Native half of <see cref="SignalGroups"/> from
    /// field presence. Called on the engine thread on the RESAMPLED frame
    /// (EngineLoop's CTM stage) so the caps always describe exactly the frame
    /// the effects receive — no per-source stamping to keep in sync, and
    /// nothing for the resampler to carry through interpolation.</summary>
    public static class SignalCaps
    {
        public static SignalGroups InferNative(in TelemetryFrame f)
        {
            var caps = SignalGroups.None;
            if (!string.IsNullOrEmpty(f.Gear))            caps |= SignalGroups.Gear;
            if (f.SteeringAngle.HasValue)                 caps |= SignalGroups.Steering;
            if (f.AccelerationSurge.HasValue
                || f.AccelerationSway.HasValue
                || f.AccelerationHeave.HasValue)          caps |= SignalGroups.AccelG;
            if (f.WheelSlip.HasValue
                || f.FrontSlipAngleRad.HasValue)          caps |= SignalGroups.SlipScalars;
            if (f.HasTireQuads)                           caps |= SignalGroups.TireQuads;
            if (f.SurfaceRumble.HasValue
                || f.OnRumbleStrip.HasValue)              caps |= SignalGroups.SurfaceFeel;
            if (f.Airborne.HasValue)                      caps |= SignalGroups.Airborne;
            if (f.CollisionMagnitude.HasValue)            caps |= SignalGroups.Collision;
            return caps;
        }
    }

    /// <summary>Default base class for sources. Handles MeasuredHz tracking
    /// (EMA on inter-frame intervals) and stamps CapturedAtTicks. Subclasses
    /// build a TelemetryFrame and call EmitFrame.</summary>
    public abstract class TelemetrySourceBase : ITelemetrySource
    {
        public abstract string Name { get; }
        public abstract bool IsEnhanced { get; }
        public abstract bool IsRunning { get; }

        // Default false. Sources that surface NumCylinders override to true.
        public virtual bool ProvidesNumCylinders => false;

        public Action<TelemetryFrame> OnFrame { get; set; }

        public abstract void Start();
        public abstract void Stop();

        public virtual void Dispose() { Stop(); }

        // Virtual-time hooks (phase 0c). Production sources run on the shared
        // Stopwatch; the replay source overrides these to drive frames on a
        // deterministic virtual clock, so the harness replays a 60 s capture
        // in ~1 s with identical rate/staleness math. Everything time-related
        // in this base class MUST go through these two members.
        protected virtual long TimestampTicks => _sw.ElapsedTicks;
        protected virtual long TicksPerSecond => Stopwatch.Frequency;

        // We smooth the inter-frame INTERVAL (an EMA on dt), then report its
        // reciprocal. Averaging 1/dt directly (the old approach) is biased
        // high: 1/x is convex, so mean(1/dt) >= 1/mean(dt) by Jensen's
        // inequality, and any timing jitter inflates the readout. UDP delivery
        // in particular is bursty: the OS hands the receive thread two
        // coalesced datagrams microseconds apart, producing a momentary
        // instantaneous rate of thousands of Hz that drags an EMA-of-rate well
        // above the true packet cadence (a real 60 Hz Forza stream read as
        // 130-150 Hz). Averaging dt linearly cancels those bursts against the
        // gaps that follow them, so 1/mean(dt) recovers the true throughput.
        // The public getter zeros out if the source has gone quiet so the UI
        // shows 0 Hz when a game is paused / unloaded rather than a stale value.
        private static readonly Stopwatch _sw = Stopwatch.StartNew();
        private long _lastFrameTicks;
        private double _emaIntervalSec;
        private const double Alpha = 0.1;       // EMA smoothing factor
        private const double IdleTimeoutSec = 1.0;

        public double MeasuredHz
        {
            get
            {
                long last = System.Threading.Volatile.Read(ref _lastFrameTicks);
                if (last == 0) return 0;
                double sinceSec = (TimestampTicks - last) / (double)TicksPerSecond;
                if (sinceSec > IdleTimeoutSec) return 0;
                double interval = _emaIntervalSec;
                return interval > 0 ? 1.0 / interval : 0;
            }
        }

        public double MsSinceLastFrame
        {
            get
            {
                long last = System.Threading.Volatile.Read(ref _lastFrameTicks);
                if (last == 0) return double.PositiveInfinity;
                return (TimestampTicks - last) * 1000.0 / TicksPerSecond;
            }
        }

        protected void EmitFrame(TelemetryFrame frame)
        {
            long now = TimestampTicks;
            long last = _lastFrameTicks;
            if (last != 0)
            {
                double dtSec = (now - last) / (double)TicksPerSecond;
                if (dtSec > 0)
                {
                    _emaIntervalSec = _emaIntervalSec > 0
                        ? _emaIntervalSec * (1.0 - Alpha) + dtSec * Alpha
                        : dtSec;
                }
            }
            System.Threading.Volatile.Write(ref _lastFrameTicks, now);
            frame.CapturedAtTicks = now;
            _lastFrame = frame;
            OnFrame?.Invoke(frame);
        }

        // Last frame emitted, for the default IsSessionActive physics proxy.
        private TelemetryFrame _lastFrame;

        // Universal "force feedback should be flowing" signal, derived from the
        // last frame so it works for any game through the SimHub fallback. False
        // when no frames are arriving (idle / paused / menu where telemetry
        // stops), otherwise true when the car looks live: engine running,
        // moving, or pedal input. Sources with an explicit session flag override.
        public virtual bool IsSessionActive
        {
            get
            {
                if (MeasuredHz <= 0) return false;   // no telemetry flowing
                var f = _lastFrame;
                return f.Rpms > 1.0 || f.SpeedKmh > 2.0 || f.Throttle01 > 0.02;
            }
        }

        // Base sources infer IsSessionActive from physics, not an authoritative
        // pause flag. Sources with a real session signal (Forza) override this.
        public virtual bool HasAuthoritativeSessionState => false;
    }
}
