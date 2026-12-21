#region Copyright & License Information
/*
 * Cameo mod
 */
#endregion

using System;
using System.Linq;
using OpenRA.Support;
using OpenRA.Traits;
using OpenRA.Mods.Cameo.Activities;
using OpenRA.Mods.Cameo.Traits;
using OpenRA.Mods.Cameo.Warheads;
using OpenRA.Mods.Generals.Activities;
using OpenRA.Mods.Generals.Traits;
using OpenRA.Mods.Generals.Warheads;

namespace OpenRA.Mods.Generals.Traits
{
	[Desc("Used only by a test map's rules (A70, 2026-11-24: the frame-time cost of an effect such as the infantry dust trail). Every LogEvery ticks from tick Start, writes to debug.log",
		"'ScriptedPerf: tick T tick_time A ms render B ms render_world C ms batches D effects E actors F', where A to C are the engine's own PerfHistory averages over the last Samples entries,",
		"E is the number of world effects (trail puffs are effects) and F the number of actors. It does nothing in any other map.")]
	public class ScriptedPerfLogInfo : TraitInfo
	{
		[Desc("First tick to log.")]
		public readonly int Start = 0;

		[Desc("Log every this many ticks.")]
		public readonly int LogEvery = 25;

		[Desc("How many PerfHistory samples each average covers.")]
		public readonly int Samples = 25;

		public override object Create(ActorInitializer init) { return new ScriptedPerfLog(this); }
	}

	public class ScriptedPerfLog : ITick
	{
		readonly ScriptedPerfLogInfo info;

		public ScriptedPerfLog(ScriptedPerfLogInfo info) { this.info = info; }

		static double Avg(string item, int n) => PerfHistory.Items.TryGetValue(item, out var p) ? p.Average(n) : -1;

		void ITick.Tick(Actor self)
		{
			var t = self.World.WorldTick;
			if (t < info.Start || info.LogEvery <= 0 || t % info.LogEvery != 0)
				return;

			var n = info.Samples;
			Log.Write("debug", FormattableString.Invariant(
				$"ScriptedPerf: tick {t} tick_time {Avg("tick_time", n):F2} ms render {Avg("render", n):F2} ms render_world {Avg("render_world", n):F2} ms batches {Avg("batches", n):F0} effects {self.World.Effects.Count()} actors {self.World.Actors.Count()}"));
		}
	}
}
