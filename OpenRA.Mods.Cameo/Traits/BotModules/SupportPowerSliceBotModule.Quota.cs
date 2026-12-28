#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more information,
 * see COPYING.
 */
#endregion

using System;
using System.Collections.Generic;
using OpenRA.Mods.AS.Traits;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Traits
{
	/// <summary>
	/// PERF-PLAYTEST-01 (row sp_quota, switch WorkQuota): the slice scan metered in work units, not candidates.
	/// The 12-07 6v6 playtest had 288 ms calls. Two costs escaped the candidate count: the whole-world legality filter ran in the tick a scan began,
	/// and each candidate's score ran area queries of up to 22 cells over a dense late-game base. Each power's scan is a SupportPowerQuotaRun: collect (one unit per
	/// legality check of the actor snapshot), score (one unit per area query and one per actor or frozen actor scored) and the final check, all on one shared budget
	/// of WorkPerTick units per bot tick. The run takes a unit only while one is left and stops inside a candidate's score when the budget is gone, so a tick never
	/// spends more than WorkPerTick (ChatGPT S5 section 5). The choice rule is the engine's, and so is the score. A tick always has at least one unit, so every scan ends.
	/// The powers take turns at the head of the tick, so one long scan cannot hold the budget for the others.
	/// </summary>
	public partial class SupportPowerSliceBotModule
	{
		// The engine world as the run reads it, for one power's scan.
		sealed class QuotaWorld : ISupportPowerQuotaWorld<Actor, WPos, object>
		{
			readonly SupportPowerSliceBotModule module;
			readonly SupportPowerInstance power;
			readonly SupportPowerDecisionAS decision;

			public QuotaWorld(SupportPowerSliceBotModule module, SupportPowerInstance power, SupportPowerDecisionAS decision)
			{
				this.module = module;
				this.power = power;
				this.decision = decision;
			}

			public int Considerations => decision.Considerations.Count;
			public int Minimum => decision.MinimumAttractiveness;
			public bool Legal(Actor candidate) => module.Info.VisionMemo ? module.LegalOnce(candidate, decision) : module.Legal(candidate, decision);

			public bool Affordable() =>
				CashLedger.CanPayNow(CashLedger.Bank(module.playerResource), power.Info.Cost);

			public WPos PositionOf(Actor candidate) => candidate.CenterPosition;

			public bool OnMap(WPos pos) => module.world.Map.Contains(module.world.Map.CellContaining(pos));

			// The two queries of SupportPowerDecisionAS.GetAttractiveness(WPos, Player) (engine/OpenRA.Mods.AS/Traits/BotModules/BotModuleLogic/SupportPowerDecisionAS.cs), as they are there.
			public void Query(WPos pos, int index, bool frozen, List<object> into)
			{
				var world = module.world;
				var radiusToUse = new WDist(decision.Considerations[index].CheckRadius.Length);
				if (!frozen)
				{
					foreach (var scrutinized in world.FindActorsInCircle(pos, radiusToUse))
						into.Add(scrutinized);

					return;
				}

				var delta = new WVec(radiusToUse, radiusToUse, WDist.Zero);
				var tl = world.Map.CellContaining(pos - delta);
				var br = world.Map.CellContaining(pos + delta);
				foreach (var scrutinized in module.player.FrozenActorLayer.FrozenActorsInRegion(new CellRegion(world.Map.Grid.Type, tl, br)))
					into.Add(scrutinized);
			}

			// SP-QUOTA-FIX-01 (ChatGPT S6 P1): the same two queries in parts of one partition bin each, so a dense query is many units, not one.
			// Actors: the ActorMap bins the circle's box covers (one bin per part; the part box is the query box cut to that bin's coordinate range, so the
			// parts are disjoint and their union is the box), then the engine's circle test. Frozen actors: the region cut at FrozenActorLayer bin edges
			// (each part lies in one bin); a frozen building across two parts comes back twice and the run counts it once.
			public int QueryChunks(WPos pos, int index, bool frozen)
			{
				var m = module;
				var r = decision.Considerations[index].CheckRadius.Length;
				if (!frozen)
				{
					return (ActorBinOf(pos.X + r, m.actorBin, m.actorCols) - ActorBinOf(pos.X - r, m.actorBin, m.actorCols) + 1)
						* (ActorBinOf(pos.Y + r, m.actorBin, m.actorRows) - ActorBinOf(pos.Y - r, m.actorBin, m.actorRows) + 1);
				}

				FrozenRegion(pos, r, out var x0, out var x1, out var y0, out var y1);
				return AlignedParts(x0, x1, m.frozenBin) * AlignedParts(y0, y1, m.frozenBin);
			}

			public void QueryChunk(WPos pos, int index, bool frozen, int chunk, List<object> into)
			{
#if CAMEO_DEV_LOGGING
				using var queryCost = OpenRA.Mods.CA.Traits.SmartCost.Span("sp_query");
#endif
				var m = module;
				var world = m.world;
				var radiusToUse = new WDist(decision.Considerations[index].CheckRadius.Length);
				var r = radiusToUse.Length;
				if (!frozen)
				{
					var c0 = ActorBinOf(pos.X - r, m.actorBin, m.actorCols);
					var r0 = ActorBinOf(pos.Y - r, m.actorBin, m.actorRows);
					var nc = ActorBinOf(pos.X + r, m.actorBin, m.actorCols) - c0 + 1;
					var (xLo, xHi) = ActorBinSpan(c0 + chunk % nc, m.actorBin, m.actorCols);
					var (yLo, yHi) = ActorBinSpan(r0 + chunk / nc, m.actorBin, m.actorRows);
					var tl = new WPos(Math.Max(pos.X - r, xLo), Math.Max(pos.Y - r, yLo), 0);
					var br = new WPos(Math.Min(pos.X + r, xHi), Math.Min(pos.Y + r, yHi), 0);
					foreach (var scrutinized in world.ActorMap.ActorsInBox(tl, br))
						if ((scrutinized.CenterPosition - pos).HorizontalLengthSquared <= radiusToUse.LengthSquared)
							into.Add(scrutinized);

					return;
				}

				FrozenRegion(pos, r, out var x0, out var x1, out var y0, out var y1);
				var nx = AlignedParts(x0, x1, m.frozenBin);
				var (sx, ex) = AlignedPart(x0, x1, m.frozenBin, chunk % nx);
				var (sy, ey) = AlignedPart(y0, y1, m.frozenBin, chunk / nx);
				foreach (var scrutinized in module.player.FrozenActorLayer.FrozenActorsInRegion(new CellRegion(world.Map.Grid.Type, new CPos(sx, sy), new CPos(ex, ey))))
					into.Add(scrutinized);
			}

			// SP-QUOTA-FIX-01: the candidates in parts of one ActorMap bin each (the whole map, bin by bin), instead of a copy of the whole actor index in one tick.
			public int CollectChunks => module.actorCols * module.actorRows;

			public void CollectChunk(int chunk, List<Actor> into)
			{
				var m = module;
				var (xLo, xHi) = ActorBinSpan(chunk % m.actorCols, m.actorBin, m.actorCols);
				var (yLo, yHi) = ActorBinSpan(chunk / m.actorCols, m.actorBin, m.actorRows);
				foreach (var a in m.world.ActorMap.ActorsInBox(new WPos(xLo, yLo, 0), new WPos(xHi, yHi, 0)))
					into.Add(a);
			}

			// The engine's region of a frozen query (pos +- r, in cells, right and bottom exclusive as FrozenActorsInRegion reads it), cut to the cells the
			// partition stores (0 .. bins x bin size): a part outside that range finds nothing in the engine either.
			void FrozenRegion(WPos pos, int r, out int x0, out int x1, out int y0, out int y1)
			{
				var m = module;
				var delta = new WVec(r, r, 0);
				var tl = m.world.Map.CellContaining(pos - delta);
				var br = m.world.Map.CellContaining(pos + delta);
				x0 = Math.Max(0, tl.X);
				y0 = Math.Max(0, tl.Y);
				x1 = Math.Min(br.X, m.frozenCols * m.frozenBin);
				y1 = Math.Min(br.Y, m.frozenRows * m.frozenBin);
			}

			// The engine's term for one actor or frozen actor. An item found in an earlier tick that has left the world since then scores nothing.
			public int Score(object item, int index, bool frozen, bool resumed)
			{
				var consideration = decision.Considerations[index];
				var player = module.player;
				if (frozen)
				{
					var fa = (FrozenActor)item;
					if (resumed && !fa.IsValid)
						return 0;

					return consideration.GetAttractiveness(fa, player.RelationshipWith(fa.Owner), player);
				}

				var a = (Actor)item;
				if (resumed && (a.IsDead || !a.IsInWorld))
					return 0;

				// a disguised enemy that fools the bot scores nothing
				if (SquadManagerBotModuleCA.DisguiseFools(a, player.PlayerActor))
					return 0;

				// SUPPORT-POWER-VISION-MEMO-01: the engine's term without its visibility test (relation first, then types), then that test for a term
				// that is not 0, asked once per actor per tick.
				if (module.Info.VisionMemo && !decision.IgnoreVisibility)
					return module.vision.Gate(a, consideration.GetAttractiveness(a, player.RelationshipWith(a.Owner), player, true));

				return consideration.GetAttractiveness(a, player.RelationshipWith(a.Owner), player, decision.IgnoreVisibility);
			}
		}

		sealed class QuotaScan
		{
			public readonly SupportPowerQuotaRun<Actor, WPos, object> Run;
			public readonly QuotaWorld World;

			public QuotaScan(SupportPowerQuotaRun<Actor, WPos, object> run, QuotaWorld world)
			{
				Run = run;
				World = world;
			}
		}

		readonly Dictionary<SupportPowerInstance, QuotaScan> quotaRuns = [];
		readonly List<SupportPowerInstance> quotaOrder = [];
		AblationLatch ablateQuota;
		int work;
		int quotaTurn;

		bool QuotaOn => Info.WorkQuota && !ablateQuota.Off(player, AblationIds.SupportPowerQuota);

		// SP-QUOTA-FIX-01: the partition bins the parts follow, read once from the world (ActorMap.cs:202-203) and the player (FrozenActorLayer.cs:267).
		int actorBin, actorCols, actorRows, frozenBin, frozenCols, frozenRows;
		bool binsKnown;

		void KnowBins()
		{
			if (binsKnown)
				return;

			binsKnown = true;
			var size = world.Map.MapSize;
			actorBin = Math.Max(1, world.WorldActor.Info.TraitInfoOrDefault<ActorMapInfo>()?.BinSize ?? 10);
			actorCols = size.Width / actorBin + 1;
			actorRows = size.Height / actorBin + 1;
			frozenBin = Math.Max(1, player.PlayerActor.Info.TraitInfoOrDefault<FrozenActorLayerInfo>()?.BinSize ?? 10);
			frozenCols = Exts.IntegerDivisionRoundingAwayFromZero(size.Width, frozenBin);
			frozenRows = Exts.IntegerDivisionRoundingAwayFromZero(size.Height, frozenBin);
		}

		/// <summary>SP-QUOTA-FIX-01: the ActorMap bin of a world coordinate, as ActorMap.WorldCoordToBinIndex and its clamp compute it.</summary>
		public static int ActorBinOf(int worldCoord, int binSize, int count) => Math.Clamp(worldCoord / 1024 / binSize, 0, count - 1);

		/// <summary>
		/// SP-QUOTA-FIX-01: the world coordinates whose actors ActorMap keeps in `bin` (inclusive). The edge bins are open to the outside, because ActorMap
		/// clamps every position beyond the map into them.
		/// </summary>
		public static (int Lo, int Hi) ActorBinSpan(int bin, int binSize, int count) =>
			(bin <= 0 ? int.MinValue / 2 : bin * binSize * 1024, bin >= count - 1 ? int.MaxValue / 2 : (bin + 1) * binSize * 1024 - 1);

		/// <summary>SP-QUOTA-FIX-01: the parts the cell range [from, to) splits into at multiples of `bin` (0 when the range is empty).</summary>
		public static int AlignedParts(int from, int to, int bin) => to <= from ? 0 : (to - 1) / bin - from / bin + 1;

		/// <summary>SP-QUOTA-FIX-01: part `i` of the cell range [from, to) split at multiples of `bin` (from >= 0).</summary>
		public static (int Start, int End) AlignedPart(int from, int to, int bin, int i) =>
			(i == 0 ? from : (from / bin + i) * bin, Math.Min((from / bin + i + 1) * bin, to));

		readonly RetryWindow<SupportPowerInstance> staleRetries = new();

		internal sealed class RetryWindow<T>
		{
			readonly HashSet<T> retried = [];

			internal void Reset(T power) => retried.Remove(power);
			internal void Clear() => retried.Clear();

			internal int RetryAfterMiss(T power, int now, int delay, bool hadBest, bool affordable, bool ignoreVisibility)
			{
				if (hadBest && affordable && !ignoreVisibility && retried.Add(power))
					return now;

				Reset(power);
				return now + delay;
			}
		}

		// SUPPORT-POWER-VISION-MEMO-01: the visibility answers of the current tick (row support_power_vision_memo_01).
		SupportPowerVisionMemo<Actor> vision;

		// The terms of Legal, the cheap ones first, so an actor of the wrong side or type is never asked whether it is seen.
		bool LegalOnce(Actor x, SupportPowerDecisionAS decision) =>
			x.IsInWorld && !x.IsDead &&
			decision.Against.HasRelationship(player.RelationshipWith(x.Owner)) &&
			!SquadManagerBotModuleCA.DisguiseFools(x, player.PlayerActor) &&
			decision.Types.Overlaps(x.GetEnabledTargetTypes()) &&
			(decision.IgnoreVisibility || vision.Viewable(x));

		void QuotaTick(IBot bot, int now)
		{
			KnowBins();
			work = Math.Max(1, Info.WorkPerTick);

			// The answers hold for this tick only.
			if (Info.VisionMemo)
			{
				vision ??= new SupportPowerVisionMemo<Actor>(a => a.IsTargetableBy(player.PlayerActor), a => a.CanBeViewedByPlayer(player));
				vision.Clear();
			}

			// Each tick the next power goes first.
			quotaOrder.Clear();
			quotaOrder.AddRange(supportPowerManager.Powers.Values);
			var count = quotaOrder.Count;
			var first = count == 0 ? 0 : (int)((uint)quotaTurn++ % (uint)count);

			for (var i = 0; i < count; i++)
			{
				var sp = quotaOrder[(first + i) % count];
				if (sp.Disabled || !sp.Ready || !decisions.TryGetValue(sp.Info.OrderName, out var decision))
				{
					quotaRuns.Remove(sp);
					staleRetries.Reset(sp);
					continue;
				}

				if (nextScanTick.TryGetValue(sp, out var at) && now < at)
					continue;

				if (work <= 0)
					continue;

				if (!quotaRuns.TryGetValue(sp, out var scan))
				{
					if (!CashLedger.CanPayNow(CashLedger.Bank(playerResource), sp.Info.Cost))
					{
						staleRetries.Reset(sp);
						nextScanTick[sp] = now + decision.GetNextScanTime(random);
						NoteSupportPower(sp, "no_cash", false, 0, false, 0, 0, WPos.Zero, decision);
						continue;
					}

					// SP-QUOTA-FIX-01 (ChatGPT S6 P1): no copy of the whole actor index; the run takes the candidates bin by bin on the budget (CollectChunk).
					scan = new QuotaScan(new SupportPowerQuotaRun<Actor, WPos, object>(now), new QuotaWorld(this, sp, decision));
					quotaRuns[sp] = scan;
				}

				var run = scan.Run;
#if CAMEO_DEV_LOGGING
				var scanCost = OpenRA.Mods.CA.Traits.SmartCost.Span("sp_scan");
#endif
				run.Step(scan.World, ref work, now);
#if CAMEO_DEV_LOGGING
				scanCost.Dispose();
#endif
				if (!run.Done)
					continue;

				quotaRuns.Remove(sp);
				if (!run.Found)
				{
					// Keep the decision's RNG draw. This power has already consumed its turn.
					nextScanTick[sp] = staleRetries.RetryAfterMiss(sp, now, decision.GetNextScanTime(random),
						run.HasBest, run.HasBest && scan.World.Affordable(), decision.IgnoreVisibility);
					NoteSupportPower(sp, "no_target", true, run.CandidateCount, run.HasBest, run.BestScore, run.StartTick, run.BestPos, decision);
					continue;
				}

				staleRetries.Reset(sp);
				// Valid target found: the same short wait and the same order as the engine module.
				nextScanTick[sp] = now + 10;
				bot.QueueOrder(
					new Order(sp.Key, supportPowerManager.Self, Target.FromCell(world, world.Map.CellContaining(run.BestPos)), false)
					{ SuppressVisualFeedback = true, ExtraData = uint.MaxValue });
				NoteSupportPower(sp, "fired", true, run.CandidateCount, run.HasBest, run.BestScore, run.StartTick, run.BestPos, decision);
			}
		}
	}
}
