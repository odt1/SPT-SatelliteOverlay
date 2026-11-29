using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using BepInEx;
using BepInEx.Bootstrap;
using SatelliteOverlay.Client.Game;
using UnityEngine;

namespace SatelliteOverlay.Client.Overlays;

/// <summary>
/// "Measure the cost of the minimap": in a raid, takes the minimap through hidden, parked and live at several frame rate
/// caps, and writes the game's frame times in each to the log.
/// </summary>
/// <remarks>
/// Every step sits between two hidden ones, and its cost is the difference to their average, so a scene that slowly
/// changes (bots, the light) counts for little. A step lasts <see cref="StepSeconds"/>, of which the first
/// <see cref="SettleSeconds"/> are left out: the switch itself is not the cost. The lines carry the wall-clock time, to
/// line them up with tools/sample-usage.ps1, which samples the browser's own CPU and GPU use from outside the game.
/// </remarks>
internal sealed class CostMeter
{
    private const float StepSeconds = 8f;
    private const float SettleSeconds = 2f;
    private const float StartDelay = 3f;
    private const int Rounds = 2;
    private const string ConfigurationManager = "com.bepis.bepinex.configurationmanager";

    private sealed class Step
    {
        internal Step(string name, Minimap.Test mode, int fps)
        {
            Name = name;
            Mode = mode;
            Fps = fps;
        }

        internal string Name { get; }
        internal Minimap.Test Mode { get; }
        internal int Fps { get; }

        // the mean frame time, in ms
        internal double Ms { get; set; }
    }

    private readonly Settings settings;
    private readonly Minimap minimap;
    private readonly Flyout flyout;
    private readonly List<float> frames = new(4096);
    private List<Step> steps;
    private int current = -1;
    private float stepAt;
    private DateTime measuredFrom;

    // Armed, not yet running: starts this long after the settings window was last seen open.
    private float startAt = -1f;

    private object manager;
    private PropertyInfo displaying;

    internal CostMeter(Settings settings, Minimap minimap, Flyout flyout)
    {
        this.settings = settings;
        this.minimap = minimap;
        this.flyout = flyout;
        settings.SettingChangedFor(settings.MeasureCost, OnSetting);
        // left on by a game that closed during a measurement: it never starts on its own
        if (settings.MeasureCost.Value)
            settings.MeasureCost.Value = false;
    }

    private bool Busy => current >= 0 || startAt >= 0f;

    private void OnSetting()
    {
        bool on = settings.MeasureCost.Value;
        if (on && !Busy)
        {
            if (!RaidState.InRaid || !RaidState.GameplayVisible)
            {
                Plugin.Log.LogWarning("cost measurement: only in a raid, with the raid on screen.");
                settings.MeasureCost.Value = false;
                return;
            }

            startAt = Time.realtimeSinceStartup + StartDelay;
            Plugin.Log.LogInfo(
                $"cost measurement: starts {StartDelay:0} s after the settings window is closed. Stand still and look at one spot."
            );
        }
        else if (!on && Busy)
        {
            Stop("turned off");
        }
    }

    /// <summary>Call once per frame, before the minimap's Update.</summary>
    internal void Update()
    {
        if (!Busy)
            return;
        string why =
            !RaidState.InRaid ? "the raid ended"
            : !RaidState.GameplayVisible ? "the raid left the screen"
            : flyout != null && flyout.Shown ? "the flyout opened"
            : null;
        if (why != null)
        {
            Stop(why);
            return;
        }

        float now = Time.realtimeSinceStartup;
        if (current < 0)
        {
            if (SettingsWindowOpen())
                startAt = now + StartDelay;
            else if (now >= startAt)
            {
                startAt = -1f;
                steps = Plan();
                Plugin.Log.LogInfo(
                    FormattableString.Invariant(
                        $"cost measurement running: {steps.Count} steps of {StepSeconds:0} s, about {steps.Count * StepSeconds / 60f:0.0} min"
                    )
                );
                Begin(0, now);
            }

            return;
        }

        if (SettingsWindowOpen())
        {
            Stop("the settings window opened");
            return;
        }

        if (now - stepAt >= SettleSeconds)
        {
            if (frames.Count == 0)
                measuredFrom = DateTime.Now;
            frames.Add(Time.unscaledDeltaTime);
        }

        if (now - stepAt < StepSeconds)
            return;
        End(current);
        if (current + 1 < steps.Count)
            Begin(current + 1, now);
        else
            Finish();
    }

    private List<Step> Plan()
    {
        int cap = settings.FrameCap.Value;
        var plan = new List<Step>();
        for (int round = 0; round < Rounds; round++)
        {
            foreach (
                Step step in new[]
                {
                    new Step("parked", Minimap.Test.Parked, cap),
                    new Step("live, 15 fps cap", Minimap.Test.Live, 15),
                    new Step("live, 30 fps cap", Minimap.Test.Live, 30),
                    new Step("live, 60 fps cap", Minimap.Test.Live, 60),
                    new Step("live, uncapped", Minimap.Test.Live, 0),
                }
            )
            {
                plan.Add(new Step("hidden", Minimap.Test.Hidden, cap));
                plan.Add(step);
            }
        }

        plan.Add(new Step("hidden", Minimap.Test.Hidden, cap));
        return plan;
    }

    private void Begin(int index, float now)
    {
        current = index;
        stepAt = now;
        frames.Clear();
        Step step = steps[index];
        minimap.SetTest(step.Mode, step.Fps);
    }

    private void End(int index)
    {
        Step step = steps[index];
        int n = frames.Count;
        if (n == 0)
            return;
        float[] sorted = frames.ToArray();
        Array.Sort(sorted);
        double seconds = sorted.Sum(dt => (double)dt);
        step.Ms = seconds / n * 1000.0;
        double slowest = sorted[(int)((n - 1) * 0.99)] * 1000.0;
        Plugin.Log.LogInfo(
            FormattableString.Invariant(
                $"cost {index + 1:00}/{steps.Count} {step.Name} {measuredFrom:HH:mm:ss.fff}-{DateTime.Now:HH:mm:ss.fff}: {n / seconds:0.0} fps, {step.Ms:0.00} ms a frame, 1% of frames {slowest:0.00} ms or slower"
            )
        );
    }

    private void Finish()
    {
        var hidden = steps.Where(s => s.Mode == Minimap.Test.Hidden).Select(s => s.Ms).ToList();
        var costs = new List<(string Name, double Delta)>();
        for (int i = 1; i < steps.Count - 1; i++)
        {
            if (steps[i].Mode != Minimap.Test.Hidden)
                costs.Add((steps[i].Name, steps[i].Ms - (steps[i - 1].Ms + steps[i + 1].Ms) / 2.0));
        }

        double baseMs = hidden.Average();
        string parts = string.Join(
            "; ",
            costs
                .GroupBy(c => c.Name)
                .Select(g =>
                    FormattableString.Invariant(
                        $"{g.Key} {g.Average(c => c.Delta):+0.00;-0.00} ms ({string.Join(", ", g.Select(c => c.Delta.ToString("+0.00;-0.00", System.Globalization.CultureInfo.InvariantCulture)))})"
                    )
                )
        );
        Plugin.Log.LogInfo(
            FormattableString.Invariant(
                $"cost summary, frame time against the minimap hidden ({baseMs:0.00} ms, {1000.0 / baseMs:0.0} fps; hidden ranged {hidden.Min():0.00}-{hidden.Max():0.00} ms): {parts}"
            )
        );
        Stop(null);
    }

    private void Stop(string why)
    {
        current = -1;
        startAt = -1f;
        steps = null;
        frames.Clear();
        minimap.SetTest(null, 0);
        if (why != null)
            Plugin.Log.LogWarning($"cost measurement stopped: {why}");
        else
            Plugin.Log.LogInfo("cost measurement done");
        if (settings.MeasureCost.Value)
            settings.MeasureCost.Value = false;
    }

    private bool SettingsWindowOpen()
    {
        if (manager == null)
        {
            if (
                !Chainloader.PluginInfos.TryGetValue(ConfigurationManager, out PluginInfo info)
                || info.Instance == null
            )
                return false;
            manager = info.Instance;
            displaying = manager.GetType().GetProperty("DisplayingWindow");
        }

        return displaying?.GetValue(manager) is true;
    }
}
