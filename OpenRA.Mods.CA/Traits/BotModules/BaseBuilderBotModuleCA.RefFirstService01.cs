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
	public partial class BaseBuilderBotModuleCA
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

		public bool RefFirstServiceArmed => Info.RefFirstService01 && RefineryFirstArmed
			&& !ablateRefFirstService.Off(player, AblationIds.RefFirstService01);

		internal RefineryAnchorClaim? FirstServiceClaim()
		{
			if (!RefFirstServiceArmed)
				return null;

			firstServiceLaw = RefineryLawProvider();
			if (firstServiceLaw == null || !firstServiceLaw.RefinerySiteSearch.Enabled)
				return null;

			RefreshStarts();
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
	}
}
