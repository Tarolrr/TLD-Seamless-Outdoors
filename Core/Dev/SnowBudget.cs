using System;
using System.Diagnostics;
using UnityEngine;

namespace SeamlessOutdoors
{
    // Experimental feedback controller for background near-snow work only.
    internal static class SnowBudget
    {
        private const int Window = 120;
        private static readonly double[] Times = new double[Window], Sorted = new double[Window];
        private static int s_Count, s_Head;
        private static long s_Last;
        private static float s_Next;
        private static double s_Scale = 1.0;
        public static double Scale => SeamlessOutdoorsMod.AdaptiveSnowBudget.Value ? s_Scale : 1.0;
        public static double P95 { get; private set; }
        public static double Average { get; private set; }
        public static double TargetMs => 1000.0 / Math.Max(15.0, Math.Min(240.0, SeamlessOutdoorsMod.SnowTargetFps.Value));
        public static void Frame()
        {
            long now = Stopwatch.GetTimestamp();
            double ms = s_Last == 0 ? 0 : (now - s_Last) * 1000.0 / Stopwatch.Frequency;
            s_Last = now;
            if (!SeamlessOutdoorsMod.AdaptiveSnowBudget.Value || Time.timeScale <= 0f || ModServices.SnowWorld.Priming || ModServices.SnowWorld.Warming || ModServices.SnowBench.Running || ms <= 0 || ms > 250)
            {
                s_Count = s_Head = 0; P95 = Average = 0; s_Next = Time.realtimeSinceStartup + 1f;
                return;
            }
            Times[s_Head] = ms; s_Head = (s_Head + 1) % Window; if (s_Count < Window) s_Count++;
            if (s_Count < 60 || Time.realtimeSinceStartup < s_Next) return;
            s_Next = Time.realtimeSinceStartup + 1f;
            Array.Copy(Times, Sorted, s_Count); Array.Sort(Sorted, 0, s_Count);
            double sum = 0; for (int i = 0; i < s_Count; i++) sum += Times[i];
            Average = sum / s_Count;
            P95 = Sorted[(int)Math.Ceiling(s_Count * 0.95) - 1];
            if (P95 > TargetMs * 1.20) { s_Scale = Math.Max(0.2, s_Scale - 0.30); }
            else if (P95 > TargetMs * 1.10) { s_Scale = Math.Max(0.2, s_Scale - 0.15); }
            else if (P95 <= TargetMs * 1.05) { s_Scale = Math.Min(1.0, s_Scale + 0.10); }
        }
    }
}
