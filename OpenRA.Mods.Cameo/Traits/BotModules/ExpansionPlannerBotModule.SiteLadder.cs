#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using System.Collections.Generic;
using System.Linq;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	// EXP-FOLLOWUP-01 (d1) (M7 site ladder, row exp_site_ladder; design 01 + addendum 02). State, rows and switch only: nothing here queues, orders or places.
	// Every expansion yard with an exp_ref_txn record keeps its site counts, read from the replan's own-actor census (no second actor walk, no circle query):
	// each own building counts at the nearest ladder yard inside the site radius (the base builder's ExpansionSafetyScanCells). The rung is derived from the
	// counts (F3). The state runs in every build (F9); only the three rows are DEV (Conditional CAMEO_DEV_LOGGING). A yard that turns back into an MCV is
	// packed, not lost (F4): the pack-up is seen when the MCV is added (the transform adds it while the yard is still in the world, marked for disposal).
	public partial class ExpansionPlannerBotModule
	{
		AblationLatch ablateExpSiteLadder;
		bool siteLadderHooked;

		bool SiteLadderOn => ExpRefTxnOn && Info.ExpSiteLadder && !ablateExpSiteLadder.Off(player, AblationIds.ExpSiteLadder);

		/// <summary>One replan's ladder walk: the live ladder yards (in yard id order), their site centres and the counts filled by the census.</summary>
		sealed class SiteLadderCensus
		{
			public ExpansionRefineryTxn.Record[] Records;
			public CPos[] Centres;
			public ExpansionSiteLadder.Tally[] Tallies;
			public int Radius;
			public ExpansionSiteLadder.ProductionKind OwnedKinds;
			public IReadOnlySet<string> Barracks;
			public IReadOnlySet<string> Vehicles;
			public IReadOnlySet<string> Production;
			public IReadOnlySet<string> Naval;
			public IReadOnlySet<string> Radar;
		}

		void HookSiteLadder(ExpansionPlannerBotModuleInfo info)
		{
			if (!info.ExpRefTxn || !info.ExpSiteLadder)
				return;

			siteLadderHooked = true;
			world.ActorRemoved += SiteLadderActorRemoved;
		}

		void UnhookSiteLadder()
		{
			if (siteLadderHooked)
				world.ActorRemoved -= SiteLadderActorRemoved;

			siteLadderHooked = false;
		}

		// Before the census walk: the live ladder yards. Null = the ladder is off or has no yard (the walk then does nothing extra).
		SiteLadderCensus SiteLadderBegin()
		{
			if (refineryTxn.Count == 0 || !SiteLadderOn)
				return null;

			List<ExpansionRefineryTxn.Record> records = null;
			List<CPos> centres = null;
			foreach (var r in refineryTxn.Records)
			{
				if (r.DeathTick >= 0 || r.PackedTick >= 0)
					continue;

				var yard = world.GetActorById(r.YardId);
				if (yard == null || yard.IsDead || !yard.IsInWorld || yard.Owner != player)
					continue;

				(records ??= new List<ExpansionRefineryTxn.Record>()).Add(r);
				(centres ??= new List<CPos>()).Add(world.Map.CellContaining(yard.CenterPosition));
			}

			if (records == null)
				return null;

			var bb = baseBuilders?.FirstOrDefault(b => b.IsTraitEnabled())?.Info;
			return new SiteLadderCensus
			{
				Records = records.ToArray(),
				Centres = centres.ToArray(),
				Tallies = new ExpansionSiteLadder.Tally[records.Count],
				Radius = bb?.ExpansionSafetyScanCells ?? ExpansionSiteLadder.DefaultSiteRadiusCells,
				Barracks = bb?.BarracksTypes,
				Vehicles = bb?.VehiclesFactoryTypes,
				Production = bb?.ProductionTypes,
				Naval = bb?.NavalProductionTypes,
				Radar = bb?.SemanticRadarTypes,
			};
		}

		// In the census walk, for every own in-world building: its production kinds count toward "owned anywhere"; the rest only at the nearest ladder yard in range.
		void SiteLadderTally(SiteLadderCensus c, Actor a)
		{
			var info = a.Info;
			var kind = ExpansionSiteLadder.Kind(info.Name, c.Barracks, c.Vehicles, c.Production, c.Naval);
			c.OwnedKinds |= kind;

			var i = ExpansionSiteLadder.NearestWithin(world.Map.CellContaining(a.CenterPosition), c.Centres, c.Radius);
			if (i < 0)
				return;

			ref var t = ref c.Tallies[i];
			t.Production |= kind;
			if (info.HasTraitInfo<RefineryInfo>())
				t.Refinery = true;

			// K2: the friendly defence value is read through the one published accessor only.
			if (info.HasTraitInfo<AttackBaseInfo>())
			{
				t.DefenceValue += SiteDefenceValue.Friendly(info, a);
				t.Defences++;
			}

			if (info.HasTraitInfo<RepairsUnitsInfo>())
				t.Depot = true;

			if ((c.Radar != null && c.Radar.Contains(info.Name)) || BaseFrontBackPlannerBotModule.IsRadarProvider(info))
				t.Radar = true;
		}

		// After RefineryTxnCensus (its prune has run): every still-open ladder yard derives its rung; a changed rung or count is stored and logged.
		void SiteLadderSettle(SiteLadderCensus c)
		{
			if (c == null)
				return;

			var now = world.WorldTick;
			var required = ExpansionSiteLadder.Required(c.OwnedKinds);
			for (var i = 0; i < c.Records.Length; i++)
			{
				var r = c.Records[i];
				if (r.DeathTick >= 0 || r.PackedTick >= 0 || refineryTxn.Get(r.YardId) != r)
					continue;

				var counts = c.Tallies[i].ToCounts(required);
				var rung = ExpansionSiteLadder.Derive(counts);
				if (!ExpansionSiteLadder.RowDue(r.SiteRung, r.SiteCounts, rung, counts))
					continue;

				r.SiteRung = ExpansionSiteLadder.Label(rung);
				r.SiteCounts = counts;
				RecordSiteState(r, now);
			}
		}

		// F4: an own actor added by a ladder yard's own transform (the yard is still in the world and marked for disposal, the new actor stands at the yard's
		// cell plus the transform offset) is the yard packing up: crawl move-on, evacuation or the engine's conyard relocation. Not a loss.
		void SiteLadderNotePacked(Actor added)
		{
			ExpansionRefineryTxn.Record packed = null;
			foreach (var r in refineryTxn.Records)
			{
				if (r.DeathTick >= 0 || r.PackedTick >= 0)
					continue;

				if (YardTransformedInto(r.YardId, added))
				{
					packed = r;
					break;
				}
			}

			if (packed == null)
				return;

			packed.PackedTick = world.WorldTick;
			if (packed.Evacuation.Status == YardEvacuation.State.Ordered)
				{
					ParkEvacuatedSite(packed);
					EvacRow(packed, "outcome", "packed");
				}
			RecordSiteLadderEnd("exp_yard_packed", packed, world.WorldTick);
		}

		// The deploy pairing (TxnTransformedInto) run the other way: the yard is the one being disposed, the added actor is what it transforms into.
		bool YardTransformedInto(uint yardId, Actor added)
		{
			var yard = world.GetActorById(yardId);
			if (yard == null)
				return false;

			foreach (var t in yard.Info.TraitInfos<TransformsInfo>())
				if (ExpansionRefineryTxn.TransformMatches(yard.IsInWorld, yard.WillDispose, yard.Owner == player, t.IntoActor, added.Info.Name,
					yard.Location, t.Offset, added.Location))
					return true;

			return false;
		}

		// The exact tick and cause of a loss: a ladder yard leaving the world that was not packed. A live own yard that leaves the world without being disposed is
		// an owner change (the engine removes it, sets the new owner, then adds it again).
		void SiteLadderActorRemoved(Actor a)
		{
			if (a.Owner != player || refineryTxn.Count == 0 || !SiteLadderOn)
				return;

			var r = refineryTxn.Get(a.ActorID);
			if (r == null || r.DeathTick >= 0 || r.PackedTick >= 0)
				return;

			SiteLadderLost(r, ExpansionSiteLadder.LossCause(true, a.IsDead, a.WillDispose, true), world.WorldTick);
		}

		// The fallback: a record pruned with no pack-up and no loss seen (the census already missed the yard, for example dead but not yet removed this tick).
		void SiteLadderPruned(ExpansionRefineryTxn.Record r, int now)
		{
			if (r.DeathTick >= 0 || r.PackedTick >= 0)
				return;

			var yard = world.GetActorById(r.YardId);
			SiteLadderLost(r, ExpansionSiteLadder.LossCause(yard != null, yard?.IsDead ?? false, yard?.WillDispose ?? false, yard != null && yard.Owner != player), now);
		}

		void SiteLadderLost(ExpansionRefineryTxn.Record r, string cause, int tick)
		{
			r.DeathTick = tick;
			r.LostCause = cause;
			if (r.Evacuation.Status == YardEvacuation.State.Ordered)
				EvacRow(r, "outcome", cause);
			RecordSiteLadderEnd("exp_yard_lost", r, tick);
		}

		// Observation only (DEV): exp_site_state, on a rung or count change only.
		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void RecordSiteState(ExpansionRefineryTxn.Record r, int tick)
		{
			if (r == null || decisionHub?.Decisions.Enabled != true)
				return;

			var c = r.SiteCounts;
			decisionHub.Decisions.Commit(BotDecisionLine.Begin("decision", tick, ModuleId)
				.Int("seat", Seat)
				.Str("decision", "exp_site_state")
				.Long("yard_id", r.YardId)
				.Int("cx", r.YardCell.X)
				.Int("cy", r.YardCell.Y)
				.Int("deploy_tick", r.DeployTick)
				.Str("rung", r.SiteRung)
				.Bool("ref", c.Refinery)
				.Int("def_value", c.DefenceValue)
				.Int("def_floor", ExpansionSiteLadder.DefenceFloorValue)
				.Int("def_n", c.Defences)
				.Str("prod_have", ExpansionSiteLadder.Kinds(c.ProductionHave))
				.Str("prod_missing", ExpansionSiteLadder.Kinds(c.ProductionMissing))
				.Bool("depot", c.Depot)
				.Bool("radar", c.Radar));
		}

		// Observation only (DEV): exp_yard_lost (killed, removed, captured, gone) and exp_yard_packed, once per record. The rung is the last one logged.
		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void RecordSiteLadderEnd(string decision, ExpansionRefineryTxn.Record r, int tick)
		{
			if (r == null || decisionHub?.Decisions.Enabled != true)
				return;

			var line = BotDecisionLine.Begin("decision", tick, ModuleId)
				.Int("seat", Seat)
				.Str("decision", decision)
				.Long("yard_id", r.YardId)
				.Int("cx", r.YardCell.X)
				.Int("cy", r.YardCell.Y)
				.Int("deploy_tick", r.DeployTick);
			if (r.PackedTick >= 0)
				line.Int("packed_tick", r.PackedTick);
			else
				line.Int("death_tick", r.DeathTick).Str("cause", r.LostCause);

			decisionHub.Decisions.Commit(line
				.Str("rung", r.SiteRung ?? ExpansionSiteLadder.RungNone)
				.Int("age", tick - r.DeployTick));
		}
	}
}
