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
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.CA.Traits
{
	public partial class BaseBuilderBotModuleCA : INotifyBuildingPlaced
	{
		const string RefFirstServiceOtherStarts = "ref.first_service_other_starts";
		AblationLatch ablateRefFirstService;
		IBotExpansionTargetProvider firstServiceLaw;
		IBotLearnedKnobs firstServiceKnobs;
		bool firstServiceKnobsResolved;
		int firstServiceOtherStarts;
		int firstServiceProofTick = -1;
		readonly Dictionary<(int Field, CPos Anchor), int> firstServiceSavingRetry = new();
		RefineryAnchorClaim? firstServiceSavingClaim;
		ProductionQueue firstServiceSavingQueue;
		int firstServiceSavingSince = -1;
		AblationLatch ablateRefineryBeforeTech;
		RefineryAnchorClaim? refineryBeforeTechClaim;
		int refineryBeforeTechUntil;
		bool refineryBeforeTechRefused;
		int refineryBeforeTechHoldTicks;
		readonly RefineryBeforeTechHold refineryBeforeTechHolds = new();
		readonly Dictionary<CPos, (string Item, string Actor, int Until)> refineryBeforeTechPlacements = new();
		readonly List<RefineryAnchorClaim> refineryReplacementClaims = [];

		internal bool RefineryBeforeTechArmed => Info.RefineryBeforeTech01 && RefFirstServiceArmed
			&& !ablateRefineryBeforeTech.Off(player, AblationIds.RefineryBeforeTech01);

		internal bool RefineryBeforeTechType(string name) =>
			Info.TechChainTypes.Contains(name) || Info.SemanticTechCentreTypes.Contains(name);

		internal bool RefineryBeforeTechLoad(ActorInfo item) => !Info.RefineryTypes.Contains(item.Name)
			&& (RefineryBeforeTechType(item.Name) || Info.ProductionTypes.Contains(item.Name) || item.HasTraitInfo<ProductionInfo>());

		internal bool HoldStartForRefinery(string item) =>
			refineryBeforeTechHolds.Blocks(item, world.WorldTick, refineryBeforeTechHoldTicks);

		internal void NoteRefineryBeforeTechPlacement(ProductionItem item, ActorInfo actor, CPos cell)
		{
			if (!RefineryBeforeTechArmed)
				return;

			var now = world.WorldTick;
			foreach (var receipt in refineryBeforeTechPlacements)
				if (receipt.Value.Until <= now)
					refineryBeforeTechPlacements.Remove(receipt.Key);

			refineryBeforeTechPlacements[cell] = (item.Item, actor.Name, now + 150);
		}

		void INotifyBuildingPlaced.BuildingPlaced(Actor self, Actor building)
		{
			if (building.Owner != player)
				return;

			NoteAaStartupPlaced(building);

			var name = building.Info.Name;
			if (refineryBeforeTechPlacements.Remove(building.Location, out var receipt)
				&& receipt.Actor == name && world.WorldTick < receipt.Until)
				name = receipt.Item;

			refineryBeforeTechHolds.ItemPlaced(name);
		}

		internal void NoteRefineryRedirect(ProductionQueue queue, ProductionItem item, ExpansionDemand demand, RefineryAnchorClaim? actual = null)
		{
			if (!RefineryBeforeTechArmed || !Info.RefineryTypes.Contains(item.Item)
				|| FirstServiceFor(item) is not { } expected || firstServiceLaw is not { } law)
				return;

			var assigned = actual ?? demand?.ReservedClaim;
			var yard = law.RefineryHandoffYard(queue.Actor.ActorID, out _);
			var field = law.RefineryHandoffField(yard);
			var redirected = assigned is { } placed ? !law.FirstServiceSameField(expected, placed)
				: field.HasValue && field.Value != expected.FieldCenter;
			if (!redirected)
				return;

			ForgetFirstService(item);
			if (!refineryReplacementClaims.Exists(claim => law.FirstServiceSameField(claim, expected)))
				refineryReplacementClaims.Add(expected);
		}

		internal void NoteRefineryBeforeTech(RefineryAnchorClaim claim, bool affordable, bool terminal)
		{
			if (!RefineryBeforeTechArmed || firstServiceLaw == null)
				return;

			if (refineryBeforeTechClaim is { } held && firstServiceLaw.FirstServiceSameField(held, claim))
			{
				refineryBeforeTechRefused |= terminal;
				return;
			}

			if (!affordable || RefineryBeforeTechWaiting())
				return;

			var knobs = player.PlayerActor.TraitsImplementing<IBotLearnedKnobs>().FirstOrDefault();
			refineryBeforeTechClaim = claim;
			refineryBeforeTechHoldTicks = RefineryLearn.Resolve(knobs, "bb.ref_before_tech_ticks", 1200, 250, 2400);
			refineryBeforeTechUntil = world.WorldTick + refineryBeforeTechHoldTicks;
			refineryBeforeTechRefused = false;
		}

		internal bool RefineryBeforeTechWaiting() =>
			RefineryBeforeTechArmed && !refineryBeforeTechRefused && world.WorldTick < refineryBeforeTechUntil
			&& refineryBeforeTechClaim is { } claim && firstServiceLaw?.FirstServiceCurrent(claim) == true;

		public bool RefFirstServiceArmed => Info.RefFirstService01 && RefineryFirstArmed
			&& !ablateRefFirstService.Off(player, AblationIds.RefFirstService01);

		internal RefineryAnchorClaim? FirstServiceClaim(CPos? preferredAnchor = null)
		{
			if (!RefFirstServiceArmed)
				return null;

			firstServiceLaw = RefineryLawProvider();
			if (firstServiceLaw == null || !firstServiceLaw.RefinerySiteSearch.Enabled)
				return null;

			RefreshStarts();
			if (preferredAnchor is { } preferred)
				return firstServiceLaw.FirstServiceClaim(claim => claim.Anchor != preferred || FirstServiceHeld(claim));

			if (RefineryBeforeTechArmed)
			{
				refineryReplacementClaims.RemoveAll(claim => !firstServiceLaw.FirstServiceCurrent(claim));
				foreach (var replacement in refineryReplacementClaims)
					if (!FirstServiceHeld(replacement))
						return replacement;
			}

			if (refineryBeforeTechClaim is { } retained)
			{
				if (!firstServiceLaw.FirstServiceCurrent(retained))
					refineryBeforeTechClaim = null;
				else if (RefineryBeforeTechWaiting() && !FirstServiceHeld(retained))
					return retained;
			}

			return firstServiceLaw.FirstServiceClaim(FirstServiceHeld);
		}

		bool FirstServiceHeld(RefineryAnchorClaim claim) => startLedger.FirstServiceHeld(firstServiceLaw, claim);

		internal RefineryAnchorClaim? FirstServiceFor(ProductionItem item)
		{
			if (!RefFirstServiceArmed)
				return null;

			RefreshStarts();
			return startLedger.FirstServiceFor(item);
		}

		internal void BindFirstService(ProductionItem item, RefineryAnchorClaim claim) => startLedger.BindFirstService(item, claim);

		internal void ForgetFirstService(ProductionItem item) => startLedger.ForgetFirstService(item);

		internal void FirstServiceVisit(ProductionQueue queue, bool hasClaim, bool canOffer)
		{
			if (firstServiceSavingClaim is { } saving)
			{
				if (!hasClaim || firstServiceSavingQueue.Actor.IsDead || !firstServiceSavingQueue.Actor.IsInWorld
					|| firstServiceSavingQueue.Actor.Owner != player || firstServiceLaw?.FirstServiceCurrent(saving) != true
					|| ReferenceEquals(firstServiceSavingQueue, queue) && !canOffer)
					ClearFirstServiceSaving();
				else if (RefFirstServiceCA.SavingExpired(firstServiceSavingSince, world.WorldTick))
					ExpireFirstServiceSaving(saving);
			}

			if (!hasClaim && !FirstServiceQueued())
				firstServiceOtherStarts = 0;
		}

		(int Field, CPos Anchor) FirstServiceSavingKey(RefineryAnchorClaim claim)
		{
			var field = firstServiceLaw?.FirstServiceFieldId(claim) ?? -1;
			return (field, field >= 0 ? default : claim.Anchor);
		}

		bool FirstServiceLimitPaused(RefineryAnchorClaim claim) =>
			firstServiceSavingRetry.TryGetValue(FirstServiceSavingKey(claim), out var until)
			&& !RefFirstServiceCA.CanRetry(until, world.WorldTick);

		bool FirstServiceQueued() => firstServiceLaw != null && startLedger.HasQueuedFirstService(FirstServiceQueuedEligible);

		bool FirstServiceQueuedEligible(RefineryAnchorClaim claim) =>
			!FirstServiceLimitPaused(claim) && firstServiceLaw.FirstServiceCurrent(claim);

		void ClearFirstServiceSaving()
		{
			firstServiceSavingClaim = null;
			firstServiceSavingQueue = null;
			firstServiceSavingSince = -1;
		}

		void ExpireFirstServiceSaving(RefineryAnchorClaim claim)
		{
			firstServiceSavingRetry[FirstServiceSavingKey(claim)] = world.WorldTick + RefFirstServiceCA.RetryTicks(FirstServiceReleaseReason.SavingDeadline);
			firstServiceLaw?.FirstServiceDefer(claim, FirstServiceReleaseReason.SavingDeadline);
			firstServiceOtherStarts = 0;
			ClearFirstServiceSaving();
		}

		internal void FirstServiceCheck(ProductionQueue queue, RefineryAnchorClaim? claim, bool canStart, bool cashOnly)
		{
			var now = world.WorldTick;
			if (claim is not { } target || FirstServiceLimitPaused(target) || !cashOnly)
			{
				if (ReferenceEquals(firstServiceSavingQueue, queue))
					ClearFirstServiceSaving();

				if (canStart && claim is { } valid && !FirstServiceLimitPaused(valid))
					firstServiceProofTick = now;

				return;
			}

			if (firstServiceSavingClaim is not { } saving || FirstServiceSavingKey(saving) != FirstServiceSavingKey(target))
			{
				firstServiceSavingClaim = target;
				firstServiceSavingQueue = queue;
				firstServiceSavingSince = now;
			}
		}

		internal bool FirstServiceBudgetActive() =>
			RefFirstServiceCA.CanLimit(firstServiceProofTick == world.WorldTick,
				firstServiceSavingClaim.HasValue && !RefFirstServiceCA.SavingExpired(firstServiceSavingSince, world.WorldTick), FirstServiceQueued());

		internal bool FirstServiceBudgetFull()
		{
			if (!firstServiceKnobsResolved)
			{
				firstServiceKnobs = player.PlayerActor.TraitsImplementing<IBotLearnedKnobs>().FirstOrDefault();
				firstServiceKnobsResolved = true;
			}

			var limit = RefineryLearn.Resolve(firstServiceKnobs, RefFirstServiceOtherStarts, 2, 1, 4);
			return firstServiceOtherStarts >= limit;
		}

		internal void FirstServiceStarted(bool refinery, bool counted)
		{
			if (refinery)
			{
				firstServiceOtherStarts = 0;
				ClearFirstServiceSaving();
			}
			else if (counted)
				firstServiceOtherStarts++;
		}

	}

	public static partial class AblationIds
	{
		public const string RefFirstService01 = "ref_first_service_01";
		public const string RefineryBeforeTech01 = "refinery_before_tech_01";
		public const string RefMiddleSite01 = "ref_middle_site_01";
	}
}
