using System;
using System.Collections.Generic;
using System.Linq;
using FFXIVClientStructs.FFXIV.Client.Game.MJI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;

namespace IslandMammet;

/// <summary>
/// Writes planned days into the in-game workshop agenda, the same way picking crafts in the agenda
/// window does. Only runs on request, only while the agenda window is open, and only fills days whose
/// workshops are all empty (it never removes or replaces anything). Each day is re-read afterwards
/// and checked against the plan.
/// </summary>
public sealed unsafe class AgendaWriter
{
    // All pacing is in milliseconds, so it doesn't change with the frame rate.
    private const int MsPerCraft = 200;        // pace the requests instead of sending them all at once
    private const int MsSettle = 250;          // the day must stay shown and loaded this long before it's trusted
    private const int FramesSettle = 10;       // ... and for at least this many frames
    private const int MsTimeout = 8000;
    private const int MsRefresh = 2500;        // ask the agenda to reload if the day doesn't match yet

    private sealed record Entry(uint Craft, int Hour);
    private sealed record Job(int CycleIndex, string Label, List<List<Entry>> Shops);

    private enum Phase { Idle, Show, Write, Verify }

    private readonly Plugin plugin;
    private readonly Queue<Job> jobs = new();
    private readonly Queue<(uint Craft, int Hour, byte Workshop)> pending = new();
    private Job? job;
    private Phase phase = Phase.Idle;
    private long phaseStart;
    private long readySince = -1;
    private int readyFrames;
    private bool refreshed;
    private int restoreCycle = -1;
    private DateTime startedDay;

    public List<string> Log { get; } = new();
    public bool Busy => phase != Phase.Idle || jobs.Count > 0 || restoreCycle >= 0;

    public AgendaWriter(Plugin plugin) => this.plugin = plugin;

    public static bool AgendaOpen
    {
        get
        {
            var agent = AgentMJICraftSchedule.Instance();
            return agent != null && agent->AgentInterface.IsAgentActive() && agent->Data != null;
        }
    }

    /// <summary>
    /// The hour argument of MJIManager.ScheduleCraft. It isn't the hour of the cycle: the game wants
    /// (slot + 17) % 24, where slot 0 is the first hour of the cycle.
    /// </summary>
    private static byte GameHour(int slot) => (byte)((slot + 17) % 24);

    /// <summary>Queues days of a plan. Days that can't be written are skipped with a line in <see cref="Log"/>.</summary>
    public bool Start(WeekPlan plan, IEnumerable<DayPlan> days, CharacterState ch)
    {
        var workshops = ch.Island.ActiveWorkshopTiers.Length;
        if (Busy || plugin.Tracker.IsScanning || !AgendaOpen || workshops <= 0)
            return false;

        Log.Clear();
        var now = DateTime.UtcNow;
        var expectedWeek = plan.ForNextWeek ? IslandTime.NextWeekStart(now) : IslandTime.WeekStart(now);
        if (plan.WeekStart != expectedWeek)
        {
            Log.Add("This plan was made before the weekly reset. Planning again; try once the new plan shows.");
            plugin.RequestReplan();
            return false;
        }

        foreach (var day in days.Where(d => !d.Rest))
        {
            var label = $"{(plan.ForNextWeek ? "Next week" : "This week")} cycle {day.Cycle}";
            if (!plan.ForNextWeek && day.Cycle <= IslandTime.CycleNumber(now))
            {
                Log.Add($"{label}: skipped, that day has already started.");
                continue;
            }

            var shops = new List<List<Entry>>();
            string? problem = null;
            for (var i = 0; i < workshops; i++)
            {
                var entries = new List<Entry>();
                var hour = 0;
                foreach (var id in SquawkbotImport.ScheduleFor(day.Main, day.Fourth, i, workshops))
                {
                    if (!plugin.Data.Crafts.TryGetValue(id, out var craft))
                    {
                        problem ??= "it has a craft the game doesn't know";
                        continue;
                    }
                    if (craft.LevelReq > ch.Island.Rank)
                        problem ??= $"{craft.Name} isn't unlocked at your rank";
                    entries.Add(new Entry(id, hour));
                    hour += craft.Hours;
                }
                if (entries.Count == 0)
                    problem ??= "the plan has no crafts for it";
                else if (hour > 24)
                    problem ??= $"its crafts add up to {hour} hours, more than a day";
                shops.Add(entries);
            }

            if (problem != null)
                Log.Add($"{label}: skipped, {problem}.");
            else
                jobs.Enqueue(new Job(day.Cycle - 1 + (plan.ForNextWeek ? 7 : 0), label, shops));
        }

        if (jobs.Count == 0)
            return false;
        startedDay = IslandTime.DayStart(now);
        restoreCycle = AgentMJICraftSchedule.Instance()->Data->CycleDisplayed;
        return true;

    }

    public void Cancel()
    {
        if (phase != Phase.Idle || jobs.Count > 0)
            Log.Add(phase is Phase.Write or Phase.Verify
                ? $"Stopped. {job!.Label} may be part-filled; check it in game."
                : "Stopped.");
        jobs.Clear();
        pending.Clear();
        phase = Phase.Idle;
        job = null;
    }

    /// <summary>Called every frame.</summary>
    public void Step()
    {
        if (!Busy)
            return;

        var agent = AgentMJICraftSchedule.Instance();
        var mji = MJIManager.Instance();
        if (agent == null || mji == null || !agent->AgentInterface.IsAgentActive() || agent->Data == null)
        {
            // Clearing restoreCycle ends Busy, so this branch doesn't run again next frame.
            // (There's no window to restore a day on any more.)
            if (phase != Phase.Idle || jobs.Count > 0)
            {
                Log.Add("Agenda window closed.");
                Cancel();
            }
            restoreCycle = -1;
            return;
        }

        // The agenda numbers its days from the current week, so a reset would shift what we're writing to.
        if ((phase != Phase.Idle || jobs.Count > 0) && IslandTime.DayStart(DateTime.UtcNow) != startedDay)
        {
            Log.Add("The island day reset.");
            Cancel();
        }

        var data = agent->Data;
        var elapsed = Environment.TickCount64 - phaseStart;

        switch (phase)
        {
            case Phase.Idle:
                if (jobs.Count == 0)
                {
                    Restore(agent);
                    return;
                }
                job = jobs.Dequeue();
                if (Tracker.IsRestDay(data, job.CycleIndex)) // the agenda may not even switch to a rest day
                {
                    Skip("it's a rest day in game (change the rest days first)");
                    return;
                }
                agent->SetDisplayedCycle(job.CycleIndex);
                Enter(Phase.Show);
                return;

            case Phase.Show:
                if (!Settled(data))
                {
                    if (elapsed > MsTimeout) Skip("the agenda didn't finish loading that day");
                    return;
                }

                if (Tracker.IsRestDay(data, job!.CycleIndex))
                {
                    Skip("it's a rest day in game (change the rest days first)");
                    return;
                }

                if (Tracker.AnyScheduled(data))
                {
                    Skip("it already has crafts scheduled (Island Mammet only fills empty days)");
                    return;
                }

                pending.Clear();
                for (var w = 0; w < job.Shops.Count; w++)
                    foreach (var e in job.Shops[w])
                        pending.Enqueue((e.Craft, e.Hour, (byte)w));
                Enter(Phase.Write);
                return;

            case Phase.Write:
                if (elapsed < MsPerCraft)
                    return;
                if (pending.TryDequeue(out var p))
                {
                    mji->ScheduleCraft((ushort)p.Craft, GameHour(p.Hour), (byte)job!.CycleIndex, p.Workshop);
                    phaseStart = Environment.TickCount64;
                    return;
                }
                // Re-show the day so the agent reloads it, then check.
                agent->SetDisplayedCycle(job!.CycleIndex);
                refreshed = false;
                Enter(Phase.Verify);
                return;

            case Phase.Verify:
                var settled = Settled(data);
                if (settled && Matches(data, job!))
                {
                    Log.Add($"{job!.Label}: set.");
                    job = null;
                    phase = Phase.Idle;
                    return;
                }

                // The server's answer can lag behind, so only give up after the timeout.
                if (elapsed > MsTimeout)
                {
                    Log.Add(settled
                        ? $"{job!.Label}: the agenda doesn't match the plan after writing, so Island Mammet stopped. Check this day in game."
                        : $"{job!.Label}: couldn't read the day back to check it, so Island Mammet stopped. Check this day in game.");
                    jobs.Clear(); // something is off; don't keep writing
                    job = null;
                    phase = Phase.Idle;
                }
                else if (!refreshed && elapsed > MsRefresh)
                {
                    refreshed = true;
                    readySince = -1;
                    agent->SetDisplayedCycle(job!.CycleIndex);
                }
                return;
        }
    }

    private void Enter(Phase next)
    {
        phase = next;
        phaseStart = Environment.TickCount64;
        readySince = -1;
        readyFrames = 0;
    }

    /// <summary>Whether the job's day has been on screen and fully loaded for long enough to trust. Call once a frame.</summary>
    private bool Settled(AgentMJICraftSchedule.ScheduleData* data)
    {
        if (data->CycleDisplayed != job!.CycleIndex || !Tracker.AgendaReady(data))
        {
            readySince = -1;
            readyFrames = 0;
            return false;
        }
        if (readySince < 0)
        {
            readySince = Environment.TickCount64;
            readyFrames = 0;
        }
        readyFrames++;
        return readyFrames >= FramesSettle && Environment.TickCount64 - readySince >= MsSettle;
    }

    /// <summary>Same crafts at the same start hours in every planned workshop.</summary>
    private static bool Matches(AgentMJICraftSchedule.ScheduleData* data, Job job)
    {
        if (job.Shops.Count > data->WorkshopSchedules.Length)
            return false;
        for (var i = 0; i < job.Shops.Count; i++)
        {
            ref var w = ref data->WorkshopSchedules[i];
            var got = new List<Entry>();
            for (var e = 0; e < w.NumScheduleEntries && e < w.EntryData.Length; e++)
                got.Add(new Entry(w.EntryData[e].CraftObjectId, w.EntryData[e].StartingSlot));
            if (!got.OrderBy(e => e.Hour).SequenceEqual(job.Shops[i]))
                return false;
        }
        return true;
    }

    private void Skip(string why)
    {
        Log.Add($"{job!.Label}: skipped, {why}.");
        job = null;
        phase = Phase.Idle;
    }

    private void Restore(AgentMJICraftSchedule* agent)
    {
        if (restoreCycle >= 0)
            agent->SetDisplayedCycle(restoreCycle);
        restoreCycle = -1;
    }
}
