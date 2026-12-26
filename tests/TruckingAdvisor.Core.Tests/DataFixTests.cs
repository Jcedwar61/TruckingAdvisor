using TruckingAdvisor.AI;
using TruckingAdvisor.Audio;
using TruckingAdvisor.Core.Advisors;
using TruckingAdvisor.Core.Coaching;
using TruckingAdvisor.Core.Trips;
using TruckingAdvisor.Data;
using TruckingAdvisor.Presentation;
using TruckingAdvisor.Shared.Enums;
using TruckingAdvisor.Shared.Input;
using TruckingAdvisor.Shared.Interfaces;
using TruckingAdvisor.Shared.Models;
using Xunit;

namespace TruckingAdvisor.Core.Tests;

/// <summary>Trips, career data, exports, dashboard and audio: problems fixed in 3.11.0.</summary>
public sealed class DataFixTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("ta-datafix").FullName;
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private static readonly DateTimeOffset T0 = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static AtsTelemetrySnapshot Live(double second) => new()
    {
        ConnectionState = ConnectionState.Connected, Timestamp = T0.AddSeconds(second), EngineEnabled = true, GameTimeMinutes = 1000
    };

    private static MainDashboardViewModel Vm(ViewModelThreadingTests.FakeTelemetry telemetry, TruckingAdvisorDatabase? db, out CBRadioService radio)
    {
        var company = db?.LoadCompany() ?? new VirtualCompanyProfile();
        var audio = new ViewModelThreadingTests.FakeAudio();
        radio = new CBRadioService(PersonalityCatalog.CreateDefaultRoster(), company, audio, () => telemetry.LatestSnapshot, new AiSettings(), llm: null, random: new Random(3));
        return new MainDashboardViewModel(telemetry, new DrivingAnalyzer(), new FuelAndMaintenanceAdvisor(), new TripTracker(), audio, radio,
            company, db?.LoadCareer() ?? new CareerProfile(), new AiSettings(), postToUi: a => a(), db: db);
    }

    // ---- Telemetry ----

    [Fact]
    public void HarshBraking_UsesTheGamesClock_NotThePollingClock()
    {
        List<DrivingIncident> Run(double pollSeconds, ulong gameMicros)
        {
            var found = new List<DrivingIncident>();
            var analyzer = new DrivingAnalyzer();
            analyzer.IncidentDetected += (_, i) => found.Add(i);
            var a = Live(0) with { SpeedMph = 60, Brake = 1, SimulationTimeMicros = 1_000_000 };
            analyzer.EvaluateSnapshot(a, null);
            analyzer.EvaluateSnapshot(Live(pollSeconds) with { SpeedMph = 58, Brake = 1, SimulationTimeMicros = 1_000_000 + gameMicros }, a);
            return found;
        }
        // 2 mph lost over 400 ms of game time is gentle, even when two polls landed 50 ms apart.
        Assert.DoesNotContain(Run(0.05, 400_000), i => i.IncidentType == "HarshBraking");
        // The same 2 mph in 50 ms of game time is a hard stop.
        Assert.Contains(Run(0.05, 50_000), i => i.IncidentType == "HarshBraking");
    }

    [Fact]
    public void AJobLoadedFromTheMainMenu_IsMarkedMidDelivery_AndANewOneIsNot()
    {
        var tracker = new TripTracker();
        tracker.Update(Live(0) with { IsPaused = true, GameTimeMinutes = 0 });   // main menu
        tracker.Update(Live(1) with { JobActive = true, CargoName = "Lumber" }); // the save had a job
        Assert.True(tracker.ActiveTrip!.StartedMidDelivery);

        tracker = new TripTracker();
        tracker.Update(Live(0));                                                 // driving around without a job
        tracker.Update(Live(1) with { JobActive = true, CargoName = "Lumber" });
        Assert.False(tracker.ActiveTrip!.StartedMidDelivery);
    }

    [Fact]
    public void CargoDamage_SurvivesTheDelivery_WhenTheGameClearsItsValues()
    {
        var tracker = new TripTracker();
        DeliveryTripRecord? done = null;
        tracker.TripFinished += (_, t) => done = t;
        var job = Live(0) with { JobActive = true, TrailerAttached = true, CargoName = "Glass", OdometerMiles = 100 };
        tracker.Update(Live(-1));
        tracker.Update(job);
        tracker.Update(job with { Timestamp = T0.AddSeconds(1), DamageCargo = 0.07f });
        tracker.Update(Live(2) with { JobDeliveredFlag = true }); // everything about the job is zero again
        tracker.Update(Live(4) with { JobDeliveredFlag = true });
        Assert.Equal(7f, done!.AddedTrailerDamagePercent, 1);
    }

    [Fact]
    public void AClearedKey_StaysCleared_AfterARestart()
    {
        string path = Path.Combine(_dir, "controls.json");
        var set = InputBindingSet.Defaults();
        var action = set.Bindings.First(b => b.Value.Count > 0).Key;
        set.Clear(action);
        set.Save(path);
        Assert.Empty(InputBindingSet.Load(path).Bindings[action]);
    }

    [Fact]
    public void Stopping_LeavesNoGapInTheRecordedRoad()
    {
        var roads = new TruckingAdvisor.Core.Mapping.RoadMemory();
        for (int x = 100; x <= 400; x += 10) roads.Record(x, 50, moving: true);
        roads.Record(405, 50, moving: false); // a red light
        for (int x = 410; x <= 700; x += 10) roads.Record(x, 50, moving: true);
        Assert.Single(roads.Segments());
        roads.Record(5000, 50, moving: true); // a ferry still starts a new line
        roads.Record(5040, 50, moving: true);
        Assert.Equal(2, roads.Segments().Count);
    }

    // ---- Career data ----

    [Fact]
    public void DemoMode_NeverReachesTheSavedCareer_ButYourCompanyDetailsDo()
    {
        var db = new TruckingAdvisorDatabase(Path.Combine(_dir, "a.db"));
        var telemetry = new ViewModelThreadingTests.FakeTelemetry();
        var vm = Vm(telemetry, db, out _);
        telemetry.Publish(new AtsTelemetrySnapshot { IsDemoData = true, ConnectionState = ConnectionState.SimulationFallback, Timestamp = T0 });
        Assert.True(vm.Company.TotalDeliveries > 0); // the made-up history is on screen

        vm.Company.CompanyName = "Night Owl Freight";
        vm.ConfirmHandle("Owl");
        vm.SaveCompany();
        Assert.Equal(("Night Owl Freight", "Owl", 0), (db.LoadCompany().CompanyName, db.LoadCompany().PlayerHandle, db.LoadCompany().TotalDeliveries));

        // The game starts after all: the invented numbers go away before anything real is recorded.
        telemetry.Publish(Live(1));
        Assert.Equal(0, vm.Company.TotalDeliveries);
        Assert.Equal("Night Owl Freight", vm.Company.CompanyName);
        Assert.Empty(vm.TripHistory);
        Assert.Empty(vm.AllTrips);
        Assert.Empty(vm.Career.UnlockedAchievements);
        vm.Dispose();
        Assert.Equal(0, db.LoadCompany().TotalDeliveries);
        Assert.Equal(1, db.LoadCareer().Level);
    }

    [Fact]
    public void Exports_ContainEveryTrip_NotJustTheFiftyOnScreen()
    {
        var db = new TruckingAdvisorDatabase(Path.Combine(_dir, "b.db"));
        for (int i = 0; i < 60; i++) db.SaveTrip(new DeliveryTripRecord { StartedAt = T0.AddHours(i), State = DeliveryState.Completed });
        using var vm = Vm(new ViewModelThreadingTests.FakeTelemetry(), db, out _);
        Assert.Equal(50, vm.TripHistory.Count);
        Assert.Equal(60, vm.TripsForExport().Count);
    }

    [Fact]
    public void Csv_ACancelledJobEarnedNothing_AndDatesAreLocal()
    {
        var trip = new DeliveryTripRecord { StartedAt = T0, State = DeliveryState.Cancelled, RecordedRevenue = 18000 };
        string cancelled = TruckingAdvisorDatabase.ExportDeliveryReportCsv(new[] { trip });
        Assert.DoesNotContain("18000", cancelled);
        Assert.Contains(T0.ToLocalTime().ToString("yyyy-MM-dd"), cancelled);
        trip.State = DeliveryState.Completed;
        Assert.Contains("18000", TruckingAdvisorDatabase.ExportDeliveryReportCsv(new[] { trip }));
    }

    // ---- Dashboard ----

    [Fact]
    public void Dashboard_ShowsDashes_ForWhatTheGameDidNotReport()
    {
        var telemetry = new ViewModelThreadingTests.FakeTelemetry();
        using var vm = Vm(telemetry, null, out _);
        Assert.Equal(("GEAR --", "CRUISE --"), (vm.GearText, vm.CruiseText));

        var job = Live(0) with { JobActive = true, PlannedDistanceMiles = 100 };
        telemetry.Publish(job);
        Assert.Equal("GEAR N", vm.GearText);
        Assert.Equal(0, vm.TripProgressPercent); // no navigation yet: not "100% done"
        telemetry.Publish(job with { Timestamp = T0.AddSeconds(1), NavigationDistanceRemainingMiles = 40 });
        Assert.Equal(60, vm.TripProgressPercent, 1);
        telemetry.Publish(job with { Timestamp = T0.AddSeconds(2) }); // the route is being recalculated
        Assert.Equal(60, vm.TripProgressPercent, 1);
        telemetry.Publish(Live(3));
        Assert.Equal(0, vm.TripProgressPercent);
    }

    [Fact]
    public void SetupChecklist_IsTheSameList_UntilAStepChanges()
    {
        using var vm = Vm(new ViewModelThreadingTests.FakeTelemetry(), null, out _);
        var before = vm.SetupSteps;
        Assert.Same(before, vm.SetupSteps);
        vm.SetSetupStatus(gameFound: true, pluginInstalled: false);
        Assert.NotSame(before, vm.SetupSteps);
        Assert.True(vm.SetupSteps[0].Done);
    }

    // ---- Audio ----

    [Fact]
    public async Task ATransmissionLongerThanTheLimit_IsStillSentWhenTheKeyIsReleased()
    {
        using var mic = new MicrophoneRecorder { WithoutDevice = true, Limit = TimeSpan.FromMilliseconds(50) };
        var block = new byte[3200];
        mic.Start();
        mic.Feed(block, block.Length);
        await Task.Delay(100);
        mic.Feed(block, block.Length); // past the limit: the recording ends by itself
        Assert.False(mic.IsRecording);
        Assert.True(mic.HasRecording);
        Assert.True((await mic.StopAsync()).Length > 3200);
        Assert.False(mic.HasRecording);
        Assert.Empty(await mic.StopAsync()); // and only once
    }

    [Fact]
    public void TheDispatcher_KeepsAFemaleVoice_OnEveryEngine()
    {
        var dispatch = new AudioItem("Copy.", AudioPriority.Normal, VoiceId: "coral", NeuralVoice: "en-US-MichelleNeural");
        var trucker = dispatch with { NeuralVoice = "en-US-GuyNeural|-20%" };
        foreach (var engine in new[] { VoiceEngine.Local, VoiceEngine.LocalKokoro })
        {
            Assert.NotEqual(WindowsAudioSink.LocalSpeaker(trucker, engine), WindowsAudioSink.LocalSpeaker(dispatch, engine));
            Assert.Equal(WindowsAudioSink.LocalSpeaker("coral", engine), WindowsAudioSink.LocalSpeaker(trucker, engine));
        }
        Assert.True(WindowsAudioSink.IsFemale("en-US-AvaNeural|-10%"));
        Assert.False(WindowsAudioSink.IsFemale("en-US-GuyNeural"));
        Assert.False(WindowsAudioSink.IsFemale(null));
    }
}
