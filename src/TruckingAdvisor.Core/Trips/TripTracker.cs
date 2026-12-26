using TruckingAdvisor.Core.Scoring;
using TruckingAdvisor.Shared.Enums;
using TruckingAdvisor.Shared.Models;

namespace TruckingAdvisor.Core.Trips;

/// <summary>
/// Follows the game's job flags and builds a <see cref="DeliveryTripRecord"/> from real telemetry:
/// distance from the odometer, fuel from tank level drops, time from snapshot timestamps,
/// damage as the increase since the trip started.
///
/// Lifecycle: JobStarted -> CargoAttached -> Underway (-> TrailerDisconnectedMidTrip) -> Completed / Cancelled.
/// If the app starts while a job is already running, the trip is marked StartedMidDelivery
/// and its stats only cover the part this app saw.
/// Demo snapshots are ignored so they never pollute career stats.
/// </summary>
public sealed class TripTracker
{
    private readonly DriverScoringEngine _scoring;
    /// <summary>The truck was seen on the road without a job, so a job appearing now really starts now (not a loaded save).</summary>
    private bool _sawFreeRoam;
    private AtsTelemetrySnapshot? _last;
    private float _baseTruckDamage, _baseTrailerDamage;
    private double _speedSum;
    private long _speedSamples;
    private bool _deliveredBaseline, _cancelledBaseline;
    private uint _deadline;
    private DateTimeOffset? _jobEndedAt;
    /// <summary>How long to wait for the delivered/cancelled flag after the job disappears.</summary>
    public static readonly TimeSpan EndGracePeriod = TimeSpan.FromSeconds(10);
    private bool _rebaselineOnReconnect;
    /// <summary>The last live snapshot, kept across disconnects (unlike <see cref="_last"/>).</summary>
    private AtsTelemetrySnapshot? _lastLive;
    /// <summary>A gap shorter than this, with the game clock still moving forward, is a stall, not a restart.</summary>
    public static readonly TimeSpan MaxStallGap = TimeSpan.FromSeconds(30);
    /// <summary>Set when an end flag flips; the trip closes on the next snapshot so the game's pay figures are in.</summary>
    private DeliveryState? _pendingFinal;

    public DeliveryTripRecord? ActiveTrip { get; private set; }

    /// <summary>Raised when a trip finishes (completed or cancelled), with its final score.</summary>
    public event EventHandler<DeliveryTripRecord>? TripFinished;
    public event EventHandler<DeliveryState>? StateChanged;

    public TripTracker(DriverScoringEngine? scoring = null) => _scoring = scoring ?? new DriverScoringEngine();

    public void Update(AtsTelemetrySnapshot s)
    {
        if (s.IsDemoData || !s.IsLive)
        {
            // An end event was seen right before the connection dropped: close the trip with what we have.
            if (_pendingFinal is { } pending && ActiveTrip is not null && _last is not null) Finish(_last, pending, eventSeen: true);
            _sawFreeRoam = false;
            _last = null; // don't bridge distance across a disconnect
            _rebaselineOnReconnect = ActiveTrip is not null;
            return;
        }

        // Main menu / loading screen: the plugin is already active (paused, no game time yet) before a profile is loaded.
        if (s.IsPaused && !s.JobActive && s.GameTimeMinutes == 0) return;

        var previousLive = _lastLive;
        _lastLive = s;
        if (previousLive is not null && previousLive.GameId != s.GameId)
        {
            // Switched between ATS and ETS2: the other game's flags mean nothing for this trip, and its
            // job can't be this one. Close the old trip unpaid (as when a job vanishes) and start over.
            _last = null;
            _rebaselineOnReconnect = false;
            _sawFreeRoam = false;
            if (ActiveTrip is not null) Finish(s, DeliveryState.Cancelled);
            if (s.JobActive) StartTrip(s, startedMidDelivery: true);
            _last = s;
            return;
        }
        else if (_rebaselineOnReconnect && previousLive is not null && IsSameGameSession(previousLive, s))
        {
            // Only a short stall (game hitch): the plugin kept its flags, so an event during the gap is real.
            _rebaselineOnReconnect = false;
        }

        if (ActiveTrip is null)
        {
            if (s.JobActive) StartTrip(s, startedMidDelivery: !_sawFreeRoam);
            else if (!s.IsPaused) _sawFreeRoam = true;
            _last = s;
            return;
        }

        if (_rebaselineOnReconnect)
        {
            // The game (and plugin) may have restarted, which resets the event flags to false.
            // Take fresh baselines instead of mistaking the reset for a delivery.
            _rebaselineOnReconnect = false;
            _deliveredBaseline = s.JobDeliveredFlag;
            _cancelledBaseline = s.JobCancelledFlag;
            _jobEndedAt = null;
            if (!s.JobActive) { _last = s; return; }
            if (IsDifferentJob(ActiveTrip, s)) // another profile or save was loaded
            {
                Finish(s, DeliveryState.Cancelled);
                StartTrip(s, startedMidDelivery: true);
                _last = s;
                return;
            }
        }

        // The job vanished and a different one appeared without any event: close the old trip first.
        if (_jobEndedAt is not null && s.JobActive && IsDifferentJob(ActiveTrip!, s))
        {
            Finish(s, DeliveryState.Cancelled);
            StartTrip(s, startedMidDelivery: false);
            _last = s;
            return;
        }

        if (_pendingFinal is { } final)
        {
            _pendingFinal = null;
            Finish(s, final, eventSeen: true);
            _last = s;
            return;
        }

        Accumulate(s);
        if (s.JobDeadlineGameMinutes > 0) _deadline = s.JobDeadlineGameMinutes;

        // The plugin flips these flags on each event, so a change from the trip-start value is the event.
        // It flips the flag first and writes revenue/XP right after, so close the trip one snapshot later.
        if (s.JobDeliveredFlag != _deliveredBaseline) _pendingFinal = DeliveryState.Completed;
        else if (s.JobCancelledFlag != _cancelledBaseline) _pendingFinal = DeliveryState.Cancelled;
        else if (!s.JobActive)
        {
            // Job vanished without a flag yet; the event may land a moment later. If it never does
            // (profile change, quit to menu), record the trip as not completed.
            _jobEndedAt ??= s.Timestamp;
            if (s.Timestamp - _jobEndedAt.Value >= EndGracePeriod) Finish(s, DeliveryState.Cancelled);
        }
        else
        {
            _jobEndedAt = null;
            SetState(NextInProgressState(s));
        }

        _last = s;
    }

    /// <summary>Adds a game-reported fine, toll, fare or refuel to the active trip.</summary>
    public void RecordGameEvent(Events.GameEvent e)
    {
        var t = ActiveTrip;
        if (t is null) return;
        switch (e.Kind)
        {
            case Events.GameEventKind.Fine:
                t.Fines += e.Amount;
                t.FineCount++;
                t.FineOffences.Add(Events.GameEvent.OffenceText(e.Detail));
                break;
            case Events.GameEventKind.Toll: t.Tolls += e.Amount; break;
            case Events.GameEventKind.Ferry:
            case Events.GameEventKind.Train: t.TransportCosts += e.Amount; break;
            case Events.GameEventKind.Refuel: t.RefueledGallons += e.Gallons; break;
        }
    }

    /// <summary>Counts a coaching incident against the active trip.</summary>
    public void RecordIncident(DrivingIncident incident)
    {
        var t = ActiveTrip;
        if (t is null) return;
        incident.TripId = t.Id;
        switch (incident.IncidentType)
        {
            case "Speeding": t.SpeedingIncidents++; break;
            case "HarshBraking": t.HarshBrakingIncidents++; break;
            case "AggressiveAcceleration": t.AggressiveAccelerationIncidents++; break;
            case "OverRev": t.OverRevIncidents++; break;
        }
    }

    private void StartTrip(AtsTelemetrySnapshot s, bool startedMidDelivery)
    {
        _baseTruckDamage = s.OverallTruckDamagePercent;
        _baseTrailerDamage = MathF.Max(s.DamageTrailer, s.DamageCargo) * 100f;
        _speedSum = 0; _speedSamples = 0;
        _deliveredBaseline = s.JobDeliveredFlag;
        _cancelledBaseline = s.JobCancelledFlag;
        _deadline = s.JobDeadlineGameMinutes;
        _jobEndedAt = null;
        _pendingFinal = null;
        ActiveTrip = new DeliveryTripRecord
        {
            GameId = s.GameId,
            StartedAt = s.Timestamp,
            State = DeliveryState.JobStarted,
            StartedMidDelivery = startedMidDelivery,
            TruckMakeModel = $"{s.TruckMake} {s.TruckModel}".Trim(),
            Cargo = s.CargoName,
            CargoWeightLbs = s.CargoWeightLbs,
            Origin = s.OriginCity,
            Destination = s.DestinationCity,
            PlannedDistanceMiles = s.PlannedDistanceMiles,
            RecordedRevenue = s.JobIncome
        };
        StateChanged?.Invoke(this, DeliveryState.JobStarted);
        SetState(NextInProgressState(s));
    }

    /// <summary>
    /// True when <paramref name="after"/> comes from the same running game as <paramref name="before"/>
    /// (same game, its clock didn't go back, and only a few seconds passed): a restart can't be that quick.
    /// </summary>
    public static bool IsSameGameSession(AtsTelemetrySnapshot before, AtsTelemetrySnapshot after) =>
        before.GameId == after.GameId &&
        after.SimulationTimeMicros >= before.SimulationTimeMicros &&
        after.Timestamp - before.Timestamp is var gap && gap >= TimeSpan.Zero && gap < MaxStallGap;

    private static bool IsDifferentJob(DeliveryTripRecord t, AtsTelemetrySnapshot s) =>
        (!string.IsNullOrEmpty(t.Cargo) && !string.IsNullOrEmpty(s.CargoName) && !string.Equals(t.Cargo, s.CargoName, StringComparison.Ordinal)) ||
        (!string.IsNullOrEmpty(t.Destination) && !string.IsNullOrEmpty(s.DestinationCity) && !string.Equals(t.Destination, s.DestinationCity, StringComparison.Ordinal));

    private void Accumulate(AtsTelemetrySnapshot s)
    {
        var t = ActiveTrip!;
        if (_last is null) return;

        double dt = (s.Timestamp - _last.Timestamp).TotalSeconds;
        float dMiles = s.OdometerMiles - _last.OdometerMiles;
        // Ignore teleports, ferries/trains, and odometer resets.
        if (dMiles > 0 && dMiles < 5f) t.DistanceMiles += dMiles;

        float dFuel = _last.FuelGallons - s.FuelGallons;
        if (dFuel > 0 && dFuel < 5f) t.FuelUsedGallons += dFuel; // refuels (negative) are ignored

        if (!s.IsPaused && s.SpeedMph > 1f && dt is > 0 and < 2)
        {
            t.DrivingDuration += TimeSpan.FromSeconds(dt);
            _speedSum += s.SpeedMph;
            _speedSamples++;
        }
        t.MaxSpeedMph = MathF.Max(t.MaxSpeedMph, s.SpeedMph);
        t.AverageSpeedMph = _speedSamples > 0 ? (float)(_speedSum / _speedSamples) : 0f;
        t.AverageMpg = t.FuelUsedGallons > 0.05f ? t.DistanceMiles / t.FuelUsedGallons : 0f;
        t.AddedTruckDamagePercent = MathF.Max(0f, s.OverallTruckDamagePercent - _baseTruckDamage);
        // The plugin zeroes job and trailer data on delivery: keep the last figure seen while the job was running.
        if (s.JobActive && s.TrailerAttached)
            t.AddedTrailerDamagePercent = MathF.Max(0f, MathF.Max(s.DamageTrailer, s.DamageCargo) * 100f - _baseTrailerDamage);
        if (string.IsNullOrEmpty(t.Cargo)) t.Cargo = s.CargoName;
        if (t.RecordedRevenue == 0) t.RecordedRevenue = s.JobIncome;
        t.ScoreBreakdown = _scoring.CalculateTripScore(t);
    }

    private DeliveryState NextInProgressState(AtsTelemetrySnapshot s)
    {
        var current = ActiveTrip!.State;
        if (!s.TrailerAttached)
            return current is DeliveryState.Underway or DeliveryState.TrailerDisconnectedMidTrip
                ? DeliveryState.TrailerDisconnectedMidTrip
                : DeliveryState.JobStarted;
        return s.SpeedMph > 3f || current is DeliveryState.Underway or DeliveryState.TrailerDisconnectedMidTrip
            ? DeliveryState.Underway
            : DeliveryState.CargoAttached;
    }

    private void Finish(AtsTelemetrySnapshot s, DeliveryState final, bool eventSeen = false)
    {
        var t = ActiveTrip!;
        t.State = final;
        t.CompletedAt = s.Timestamp;
        _pendingFinal = null;
        // Only trust the game's "last delivery" figures when we saw the event for THIS trip.
        if (eventSeen && final == DeliveryState.Completed)
        {
            t.PaidRevenue = Math.Max(0, s.DeliveredRevenue);
            t.GameXp = Math.Max(0, s.DeliveredEarnedXp);
            t.UsedAutoPark = s.DeliveredWithAutoPark;
            t.AddedTrailerDamagePercent = MathF.Max(t.AddedTrailerDamagePercent, s.DeliveredCargoDamage * 100f - _baseTrailerDamage);
        }
        else if (eventSeen && final == DeliveryState.Cancelled)
        {
            t.CancelPenalty = Math.Max(0, s.CancelledPenalty);
        }
        // The game may clear the deadline on delivery, so use the last one seen during the trip.
        if (final == DeliveryState.Completed && _deadline > 0 && s.GameTimeMinutes > 0)
            t.DeliveredOnTime = s.GameTimeMinutes <= _deadline;
        t.ScoreBreakdown = _scoring.CalculateTripScore(t);
        ActiveTrip = null;
        _sawFreeRoam = false;
        StateChanged?.Invoke(this, final);
        TripFinished?.Invoke(this, t);
    }

    private void SetState(DeliveryState next)
    {
        var t = ActiveTrip!;
        if (t.State == next) return;
        t.State = next;
        StateChanged?.Invoke(this, next);
    }
}
