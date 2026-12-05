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
	}
}
