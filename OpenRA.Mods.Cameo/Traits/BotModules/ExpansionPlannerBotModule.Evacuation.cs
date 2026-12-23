using System;
using System.Collections.Generic;
using System.Linq;
using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.CA.Traits.BotModules;
using OpenRA.Mods.CA.Traits.BotModules.Squads;
using OpenRA.Mods.Common.Traits;
using OpenRA.Traits;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	internal struct YardEvacuation
	{
		internal const string Key = "exp.evac_delay_ticks";
		internal const int MinDelay = 250;
		internal const int MaxDelay = 750;
		internal const int Prior = 500;
		internal enum State { Quiet, Holdable, Outmatched, Lost, Ordered }

		internal State Status;
		internal int Since;
		internal CPos Destination;
		internal bool ReportedWait;
		internal bool TooLateReported;
		internal bool Retried;
		internal bool Exhausted;
		internal int? LastHit;
		internal CPos Origin;
		internal int OrderTick;
		internal int Anchor;
		internal int Skip;
		internal CPos AnchorCell;

		internal bool Observe(int now, int threat, long cover, int delay)
		{
			if (Status == State.Ordered)
				return false;

			if (threat <= cover + ExpansionSiteLadder.DefenceFloorValue)
			{
				Status = threat <= 0 ? State.Quiet : State.Holdable;
				ReportedWait = TooLateReported = Retried = Exhausted = false;
				Anchor = Skip = 0;
				return false;
			}

			if (Exhausted)
				return false;

			if (Status != State.Outmatched && Status != State.Lost)
				Since = now;

			Status = now - Since >= Math.Clamp(delay, MinDelay, MaxDelay) ? State.Lost : State.Outmatched;
			return Status == State.Lost;
		}

		internal bool TooLate(int now, int interval, bool inRange) =>
			inRange || (LastHit.HasValue && now - LastHit.Value <= interval);

		internal bool Refused(int now, int interval, bool packing)
		{
			if (Status != State.Ordered || now - OrderTick < interval || packing)
				return false;

			Status = State.Quiet;
			Exhausted = Retried;
			Retried = true;
			ReportedWait = TooLateReported = false;
			Anchor = Skip = 0;
			return true;
		}

		internal static int ParkUntil(int agedThreat, int prior) => agedThreat > 0 ? int.MaxValue : prior;

		internal bool Commit(CPos? site, int now)
		{
			if (Status != State.Lost || !site.HasValue)
				return false;

			Status = State.Ordered;
			Destination = site.Value;
			OrderTick = now;
			return true;
		}
	}

	public partial class ExpansionPlannerBotModule : INotifyDamage
	{
		AblationLatch ablateEvacuation;
		int evacuationFirst;
		int visibleZoneStart;

		void INotifyDamage.Damaged(Actor victim, AttackInfo e)
		{
			if (Info.ExpEvac && e.Damage?.Value > 0 && victim != null && victim.Owner == player
				&& refineryTxn.Get(victim.ActorID) is { } record)
				record.Evacuation.LastHit = victim.World.WorldTick;
		}

		bool ExposedAt(CPos center, int now)
		{
			// Only the visible armed suffix. The prefix also contains spawn guesses and loss zones.
			var zones = McvLadderZones(now);
			for (var i = visibleZoneStart; i < zones.Count; i++)
				if ((zones[i].Center - center).LengthSquared <= zones[i].RadiusCells * zones[i].RadiusCells)
					return true;

			return false;
		}

		readonly List<(CPos Site, CPos Origin, int Field, int Previous)> evacParks = new();

		void ParkEvacuatedSite(ExpansionRefineryTxn.Record r)
		{
			var index = r.Field;
			var prior = index >= 0 && parkedUntil.TryGetValue(index, out var end) ? end : 0;
			for (var i = 0; i < evacParks.Count; i++)
				if (index >= 0 ? evacParks[i].Field == index : evacParks[i].Site == r.Site && evacParks[i].Field < 0)
					return;

			evacParks.Add((r.Site, r.Evacuation.Origin, index, prior));
			if (index >= 0)
				parkedUntil[index] = int.MaxValue;
		}

		bool EvacuatedCenter(CPos site)
		{
			foreach (var park in evacParks)
				if (park.Site == site)
					return true;

			return false;
		}

		void RefreshEvacParks(int now)
		{
			for (var i = evacParks.Count - 1; i >= 0; i--)
			{
				var p = evacParks[i];
				var aged = threatProviders.MergedThreatAt(p.Origin, Info.ReplanTicks);
				var keep = aged > 0;
				if (p.Field >= 0)
				{
					if (parkedUntil.TryGetValue(p.Field, out var until) && until != int.MaxValue)
						p.Previous = Math.Max(p.Previous, until);

					if (keep || p.Previous > now)
						parkedUntil[p.Field] = YardEvacuation.ParkUntil(aged, p.Previous);
					else
						parkedUntil.Remove(p.Field);
				}

				if (keep)
					evacParks[i] = p;
				else
					evacParks.RemoveAt(i);
			}
		}

		void SettleEvacuation(IBot bot, SiteLadderCensus census, List<CPos> yards, List<(CPos Cell, int Value)> guards)
		{
			if (evacParks.Count != 0)
				RefreshEvacParks(world.WorldTick);

			if (census == null || !Info.ExpEvac || !McvSingleIssuerArmed || ablateEvacuation.Off(player, AblationIds.ExpEvac))
				return;

			var now = world.WorldTick;
			var delay = RefineryLearn.Resolve(RefineryKnobs, YardEvacuation.Key, YardEvacuation.Prior,
				YardEvacuation.MinDelay, YardEvacuation.MaxDelay);
			var radiusSq = Info.GuardRadiusCells * Info.GuardRadiusCells;
			var budget = McvLadderCA.StepBudget(Info.McvLadderCellBudget);
			var start = evacuationFirst % census.Records.Length;
			for (var offset = 0; offset < census.Records.Length; offset++)
			{
				var i = (start + offset) % census.Records.Length;
				var r = census.Records[i];
				if (r.DeathTick >= 0 || r.PackedTick >= 0 || refineryTxn.Get(r.YardId) != r)
					continue;

				ref var state = ref r.Evacuation;
				if (state.Status == YardEvacuation.State.Ordered)
				{
					if (state.Refused(now, Info.ReplanTicks, world.GetActorById(r.YardId)?.CurrentActivity is OpenRA.Mods.Common.Activities.Transform))
						EvacRow(r, "outcome", "refused");

					continue;
				}

				var center = census.Centres[i];
				var threat = threatProviders.MergedThreatAt(center, Info.ReplanTicks);
				long cover = census.Tallies[i].DefenceValue;
				if (threat > cover)
					foreach (var guard in guards)
						if ((guard.Cell - center).LengthSquared <= radiusSq)
							cover += guard.Value;

				var prior = state.Status;
				var lost = state.Observe(now, threat, cover, delay);
				if (prior != state.Status)
					EvacRow(r, "judgement", state.Status.ToString(), threat, cover, delay);

				if (!lost || budget <= 0)
					continue;

				var yard = world.GetActorById(r.YardId);
				if (yard == null || !yard.IsInWorld || yard.IsDead || yard.Owner != player || !yard.IsIdle || BotUnitLeases.Of(player).IsMcvType(yard.Info))
					continue;

				if (state.TooLate(now, Info.ReplanTicks, ExposedAt(center, now)))
				{
					if (!state.TooLateReported)
						EvacRow(r, "decision", "too_late", threat, cover, delay);

					state.TooLateReported = true;
					continue;
				}

				state.TooLateReported = false;
				state.Origin = center;
				evacuationFirst = i + 1;
				var target = EvacDestination(yard, yards, now, ref state, ref budget);
				if (!state.Commit(target, now))
				{
					if (!state.ReportedWait)
						EvacRow(r, "decision", "no_safe_site", threat, cover, delay);

					state.ReportedWait = true;
					continue;
				}

				// The yard carries this exact destination through its native pack, move and redeploy.
				// Never issue a second order to the resulting mobile actor.
				EvacRow(r, "decision", "move", threat, cover, delay);
				bot.QueueOrder(new Order("Move", yard, OpenRA.Traits.Target.FromCell(world, state.Destination), false));
				budget = 0; // One new relocation per replan.
			}
		}

		CPos? EvacDestination(Actor yard, List<CPos> yards, int now, ref YardEvacuation state, ref int budget)
		{
			var mover = yard.TraitsImplementing<TransformsIntoMobile>().FirstOrDefault(t => !t.IsTraitDisabled);
			var transform = yard.TraitsImplementing<Transforms>().FirstOrDefault(t => !t.IsTraitDisabled && !t.IsTraitPaused);
			if (mover == null || !mover.Info.RedeployAfterMove || transform == null || !transform.CanDeploy()
				|| yards.Count < 2 || pathFinder == null || player.Shroud == null || !constructionMcvTypes.Contains(transform.Info.IntoActor)
				|| !world.Map.Rules.Actors.TryGetValue(transform.Info.IntoActor, out var mobile))
				return null;

			var back = mobile.TraitInfos<TransformsInfo>().FirstOrDefault();
			var building = yard.Info.TraitInfoOrDefault<BuildingInfo>();
			var loco = world.WorldActor.TraitsImplementing<Locomotor>().FirstOrDefault(l => l.Info.Name == mover.Info.Locomotor);
			if (back == null || back.IntoActor != yard.Info.Name || building == null || loco == null)
				return null;

			var annulus = DeployAnnulusRadii();
			var max = Math.Min(annulus.Max, world.Map.Grid.MaximumTileSearchRange);
			if (max < annulus.Min)
				return null;

			var zones = McvLadderZones(now);
			for (var n = 0; n < yards.Count; n++)
			{
				state.Anchor %= yards.Count;
				var anchor = yards[state.Anchor];
				if (state.AnchorCell != anchor)
				{
					state.Skip = 0;
					state.AnchorCell = anchor;
				}

				if (anchor == yard.Location || threatProviders.MergedThreatAt(anchor) > 0)
				{
					state.Anchor++;
					state.Skip = 0;
					continue;
				}

				var index = 0;

				foreach (var cell in world.Map.FindTilesInAnnulus(anchor, annulus.Min, max))
				{
					if (index++ < state.Skip)
						continue;
					if (budget <= 0)
						return null;

					state.Skip++;
					budget--;

					if ((cell - yard.Location).LengthSquared <= Info.GuardRadiusCells * Info.GuardRadiusCells
						|| (cell - anchor).LengthSquared >= (cell - yard.Location).LengthSquared
						|| !player.Shroud.IsExplored(cell) || threatProviders.MergedThreatAt(cell) > 0
						|| !McvLadderCellOk(yard, cell, (yard.Info, building, back.Offset), zones, now, false)
						|| !pathFinder.PathMightExistForLocomotorBlockedByImmovable(loco, yard.Location + transform.Info.Offset, cell))
						continue;

					return cell;
				}

				state.Skip = 0;
				state.Anchor++;
			}

			return null;
		}

		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		void EvacRow(ExpansionRefineryTxn.Record r, string phase, string reason, int threat = 0, long cover = 0, int delay = 0)
		{
			if (decisionHub?.Decisions.Enabled != true)
				return;

			decisionHub.Decisions.Commit(BotDecisionLine.Begin("decision", world.WorldTick, ModuleId)
				.Int("seat", Seat).Str("decision", "exp_evac").Long("yard_id", r.YardId)
				.Str("phase", phase).Str("reason", reason).Int("threat", threat).Long("cover", cover)
				.Int("delay_ticks", delay).Int("since", r.Evacuation.Since)
				.Int("dest_x", r.Evacuation.Destination.X).Int("dest_y", r.Evacuation.Destination.Y));
		}
	}
}
