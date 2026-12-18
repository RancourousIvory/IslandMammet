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
    private const int FramesPerCraft = 12;     // pace the requests instead of sending them all at once
    private const int FramesToShowCycle = 20;
    private const int FramesTimeout = 180;

    private sealed record Job(int CycleIndex, string Label, List<List<uint>> Shops);

    private enum Phase { Idle, Show, Write, Verify }

    private readonly Plugin plugin;
    private readonly Queue<Job> jobs = new();
    private readonly Queue<(uint Craft, byte Hour, byte Workshop)> pending = new();
    private Job? job;
    private Phase phase = Phase.Idle;
    private int frames;
    private int restoreCycle = -1;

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

    /// <summary>Queues plan days. <paramref name="nextWeek"/> picks agenda cycles 8-14 instead of 1-7.</summary>
    public bool Start(IEnumerable<DayPlan> days, bool nextWeek, int workshops)
    {
        if (Busy || !AgendaOpen || workshops <= 0)
            return false;

        Log.Clear();
        foreach (var day in days.Where(d => !d.Rest))
        {
            var shops = new List<List<uint>>();
            for (var i = 0; i < workshops; i++)
                shops.Add(SquawkbotImport.ScheduleFor(day.Main, day.Fourth, i, workshops));
            var label = $"{(nextWeek ? "Next week" : "This week")} cycle {day.Cycle}";
            jobs.Enqueue(new Job(day.Cycle - 1 + (nextWeek ? 7 : 0), label, shops));
        }

        restoreCycle = AgentMJICraftSchedule.Instance()->Data->CycleDisplayed;
        return jobs.Count > 0;
    }

    public void Cancel()
    {
        jobs.Clear();
        pending.Clear();
        if (phase != Phase.Idle)
            Log.Add("Stopped.");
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
            // Logged once: clearing restoreCycle ends Busy, so this branch doesn't run again next frame.
            // (There's no window to restore a day on any more.)
            if (phase != Phase.Idle || jobs.Count > 0)
                Log.Add("Agenda window closed — stopped.");
            jobs.Clear();
            pending.Clear();
            phase = Phase.Idle;
            job = null;
            restoreCycle = -1;
            return;
        }

        var data = agent->Data;
        frames++;

        switch (phase)
        {
            case Phase.Idle:
                if (jobs.Count == 0)
                {
                    Restore(agent);
                    return;
                }
                job = jobs.Dequeue();
                agent->SetDisplayedCycle(job.CycleIndex);
                frames = 0;
                phase = Phase.Show;
                return;

            case Phase.Show:
                if (data->CycleDisplayed != job!.CycleIndex || frames < FramesToShowCycle)
                {
                    if (frames > FramesTimeout) Skip("the agenda didn't switch to that day");
                    return;
                }

                if (Tracker.IsRestDay(data, mji, job.CycleIndex))
                {
                    Skip("it's set as a rest day in game — change the rest days first");
                    return;
                }

                for (var i = 0; i < job.Shops.Count && i < data->WorkshopSchedules.Length; i++)
                {
                    if (data->WorkshopSchedules[i].NumScheduleEntries > 0)
                    {
                        Skip("it already has crafts scheduled (Island Mammet only fills empty days)");
                        return;
                    }
                }

                pending.Clear();
                for (var w = 0; w < job.Shops.Count; w++)
                {
                    var hour = 0;
                    foreach (var craft in job.Shops[w])
                    {
                        pending.Enqueue((craft, (byte)hour, (byte)w));
                        hour += plugin.Data.Crafts[craft].Hours;
                    }
                }
                frames = 0;
                phase = Phase.Write;
                return;

            case Phase.Write:
                if (frames < FramesPerCraft)
                    return;
                frames = 0;
                if (pending.TryDequeue(out var p))
                {
                    mji->ScheduleCraft((ushort)p.Craft, p.Hour, (byte)job!.CycleIndex, p.Workshop);
                    return;
                }
                // Re-show the day so the agent reloads it, then check.
                agent->SetDisplayedCycle(job!.CycleIndex);
                phase = Phase.Verify;
                return;

            case Phase.Verify:
                if (frames < FramesToShowCycle * 2)
                    return;
                var ok = true;
                for (var i = 0; i < job!.Shops.Count && i < data->WorkshopSchedules.Length; i++)
                {
                    ref var w = ref data->WorkshopSchedules[i];
                    var got = new List<uint>();
                    for (var e = 0; e < w.NumScheduleEntries && e < w.EntryData.Length; e++)
                        got.Add(w.EntryData[e].CraftObjectId);
                    ok &= got.SequenceEqual(job.Shops[i]);
                }

                if (ok)
                {
                    Log.Add($"{job.Label}: set.");
                }
                else
                {
                    Log.Add($"{job.Label}: the agenda doesn't match the plan after writing — stopped. Check this day in game.");
                    jobs.Clear(); // something is off; don't keep writing
                }
                job = null;
                phase = Phase.Idle;
                return;
        }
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
