using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>Prebuild owns building demand; the expansion manager owns traveller orders.</summary>
	public static class ExpansionMcvLease
	{
		public const string IssuerOwner = nameof(McvExpansionManagerBotModule);
		const string DemandOwner = nameof(BaseBuilderBotModuleCA);

		public static bool Acquire(IBotUnitLeases leases, Actor mcv, int durationTicks) => Acquire(leases, mcv, durationTicks, out _);

		/// <summary>
		/// UBA-LEASE-MIGRATE (row lease_mission_callers): the MCV goes to a NEW site while the expansion lease the caller holds (`heldToken`) stays. The token is kept and the
		/// revision goes up, so a move order queued for the old site is refused at the gate. True = the new mission began. False = nothing was begun: the row is off, or that
		/// exact lease is not the issuer's any more (the caller continues with <see cref="Acquire(IBotUnitLeases, Actor, int, long, out long)"/>), or the registry REFUSED the new
		/// mission of the lease the issuer holds. In that last case the old lease is released by its token and `heldToken` is set to 0, so the next Acquire is a fresh lease with a
		/// NEW token and the old site's queued orders are stale all the same; the retarget never goes on under a lease that still carries the old mission.
		/// </summary>
		public static bool Retarget(IBotUnitLeases leases, Actor mcv, ref long heldToken, int durationTicks)
		{
			if (leases == null || !leases.MissionCallers || heldToken == 0
				|| !(leases.LeaseOf(mcv) is BotLease lease) || lease.Owner != IssuerOwner || lease.Purpose != BotLeasePurpose.McvExpansion || lease.Token != heldToken)
				return false;

			if (leases.BeginMission(mcv, IssuerOwner, heldToken, durationTicks, out _))
				return true;

			leases.Release(mcv, IssuerOwner, heldToken);
			heldToken = 0;
			return false;
		}

		/// <summary>The heartbeat of the lease the caller holds (`heldToken`, 0 = none yet): the exact renewal when the row is on, else <see cref="Acquire(IBotUnitLeases, Actor, int, out long)"/> as before.</summary>
		public static bool Acquire(IBotUnitLeases leases, Actor mcv, int durationTicks, long heldToken, out long token)
		{
			if (leases != null && leases.MissionCallers && heldToken != 0
				&& leases.LeaseOf(mcv) is BotLease lease && lease.Owner == IssuerOwner && lease.Purpose == BotLeasePurpose.McvExpansion && lease.Token == heldToken
				&& leases.TryRenewExpected(mcv, IssuerOwner, heldToken, BotLeasePurpose.McvExpansion, durationTicks))
			{
				token = heldToken;
				return true;
			}

			return Acquire(leases, mcv, durationTicks, out token);
		}

		/// <summary>
		/// Claims or heartbeats the traveller's expansion lease and reports the token of the lease it now holds (UBA-CORE-01b). The caller
		/// keeps that token (ExpansionDemand.LeaseToken) and releases by it: a renewal keeps the token, a handoff from the demand owner
		/// returns the new one, a refused claim reports 0.
		/// </summary>
		public static bool Acquire(IBotUnitLeases leases, Actor mcv, int durationTicks, out long token)
		{
			token = 0;
			if (leases == null)
				return true;

			var held = leases.LeaseOf(mcv);
			if (held is BotLease lease)
			{
				// An emergency or any unrelated lease is never ours to hand over. The handoff names the owner and token just read, so the
				// registry refuses it if another lease took the MCV in between (R_LEASE_MERGE_01 #1).
				if (lease.Purpose != BotLeasePurpose.McvExpansion)
					return false;
				if (lease.Owner == DemandOwner)
				{
					token = leases.TransferLease(mcv, lease.Owner, lease.Token, IssuerOwner, BotLeasePurpose.McvExpansion, durationTicks);
					return token != 0;
				}

				if (lease.Owner != IssuerOwner)
					return false;
			}

			return leases.TryClaim(mcv, IssuerOwner, BotLeasePurpose.McvExpansion, durationTicks, out token);
		}

		/// <summary>
		/// Releases the lease the caller ACQUIRED, by the token it captured then (R_LEASE_MERGE_02 #1, Sol #1). The current token is never
		/// read as the caller's own: if the MCV's lease has since been replaced (a successor, an emergency, a re-claim after expiry), the
		/// captured token no longer matches and nothing is released, so cleanup of an old demand cannot drop a newer eligible lease.
		/// </summary>
		public static void Release(IBotUnitLeases leases, Actor mcv, long capturedToken)
		{
			if (leases?.LeaseOf(mcv) is BotLease lease && lease.Purpose == BotLeasePurpose.McvExpansion
				&& (lease.Owner == IssuerOwner || lease.Owner == DemandOwner) && lease.Token == capturedToken)
				leases.Release(mcv, lease.Owner, capturedToken);
		}

		/// <summary>
		/// M2-d (Fable condition C4, the Engineer PartingLease precedent): ends the issuer's lease the caller holds (`capturedToken`) by cutting it to
		/// `partingTicks`, so an order already queued under it still drains while the MCV is held, and then the lease expires by itself. Token and revision
		/// stay (a renewal), so such an order is not stale. Nothing happens when that exact lease is not the issuer's any more. A refused renewal releases by
		/// the token. True = the parting lease is set.
		/// </summary>
		public static bool Part(IBotUnitLeases leases, Actor mcv, long capturedToken, int partingTicks)
		{
			if (leases == null || capturedToken == 0 || !(leases.LeaseOf(mcv) is BotLease lease)
				|| lease.Owner != IssuerOwner || lease.Purpose != BotLeasePurpose.McvExpansion || lease.Token != capturedToken)
				return false;

			var parted = leases.MissionCallers
				? leases.TryRenewExpected(mcv, IssuerOwner, capturedToken, BotLeasePurpose.McvExpansion, partingTicks)
				: leases.TryClaim(mcv, IssuerOwner, BotLeasePurpose.McvExpansion, partingTicks);
			if (!parted)
				Release(leases, mcv, capturedToken);

			return parted;
		}
	}
}
