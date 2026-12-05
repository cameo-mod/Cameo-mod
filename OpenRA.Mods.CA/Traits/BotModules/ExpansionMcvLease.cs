using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.CA.Traits
{
	/// <summary>Prebuild owns building demand; the expansion manager owns traveller orders.</summary>
	public static class ExpansionMcvLease
	{
		public const string IssuerOwner = nameof(McvExpansionManagerBotModule);
		const string DemandOwner = nameof(BaseBuilderBotModuleCA);

		public static bool Acquire(IBotUnitLeases leases, Actor mcv, int durationTicks)
		{
			if (leases == null)
				return true;

			var held = leases.LeaseOf(mcv);
			if (held is BotLease lease)
			{
				// An emergency or any unrelated lease is never ours to hand over. UBA-CORE-01b: the handoff names the owner and token
				// just read, so the registry refuses it if another lease took the MCV in between (R_LEASE_MERGE_01 #1).
				if (lease.Purpose != BotLeasePurpose.McvExpansion)
					return false;
				if (lease.Owner == DemandOwner)
					return leases.TransferLease(mcv, lease.Owner, lease.Token, IssuerOwner, BotLeasePurpose.McvExpansion, durationTicks) != 0;
				if (lease.Owner != IssuerOwner)
					return false;
			}

			return leases.TryClaim(mcv, IssuerOwner, BotLeasePurpose.McvExpansion, durationTicks);
		}

		public static void Release(IBotUnitLeases leases, Actor mcv)
		{
			if (leases?.LeaseOf(mcv) is BotLease lease && lease.Purpose == BotLeasePurpose.McvExpansion
				&& (lease.Owner == IssuerOwner || lease.Owner == DemandOwner))
				leases.Release(mcv, lease.Owner, lease.Token); // token-required: the lease just read, not whatever the owner holds later
		}
	}
}
