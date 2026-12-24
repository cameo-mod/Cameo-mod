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

namespace OpenRA.Mods.CA.Traits.BotModules.Squads
{
	/// <summary>
	/// PRESSURE-02 D0 (USER 12-08/12-09, design pending/PRESSURE_02_D0_API_01.md plus the R1-R4 additions of Code Monkey): the contract of one early-pressure play
	/// (tank sneak, infantry rush, guerrilla, MCV snipe, ...). The director owns ONE budget and a registry of plays; a play asks for credits, starts when its own
	/// fog-honest trigger says so, and acts only through the <see cref="IPressureContext"/> (it keeps unit ids, never actor references).
	/// Phase Done = spent for this game, never restarts (R4: an abort is Done).
	/// </summary>
	public enum PressurePhase { Idle, Forming, Underway, Done }

	/// <summary>The unit categories a play can claim from the idle pool.</summary>
	public enum PressureUnitCategory { Any, Infantry, Vehicle, Tank, Fast, Air }

	/// <summary>What an observed economy site is (every kind comes from a sighting; nothing hidden is ever read).</summary>
	public enum PressureSiteKind { EnemyHarvester, EnemyRefinery, NeutralEconomy }

	/// <summary>One observed economy site: an id, the last seen cell and tick, a kind. R3: neutral economy (derricks) is its own kind.</summary>
	public readonly record struct PressureSite(uint ActorId, CPos Location, int LastSeenTick, PressureSiteKind Kind)
	{
		public uint? ObservedOwner { get; init; }
		public int FirstSeenTick { get; init; } = -1;
	}

	/// <summary>
	/// What the director shows a play each scan (read-only). A play never reads the world through it; the observed-economy and target seams are in the context.
	/// R2: AirThreatObserved is the AirDefenceAdmits input (an enemy air unit or an anti-air structure has been SEEN).
	/// </summary>
	public readonly record struct PressureView(
		int Tick,
		int CreditsOnHand,
		int IncomeEstimate,
		long ArmyValue,
		int FreeBudget,
		bool AirThreatObserved);

	/// <summary>
	/// R1: the only way a play touches units. Claims are by category and count, return opaque actor ids and are exclusive (a claimed unit is not in the
	/// idle pool any more); moves go through the RaidHarv squad path; Release gives the units back to the pool. A claim never reads a hidden actor.
	/// </summary>
	public interface IPressureContext
	{
		/// <summary>Claims up to <paramref name="count"/> idle units of the category whose value is at most <paramref name="maxUnitValue"/> (0 = no limit). May return fewer.</summary>
		IReadOnlyList<uint> Claim(string playId, PressureUnitCategory category, int count, int maxUnitValue);

		/// <summary>Moves (or attack-moves) the claimed ids to a cell. Ids that are no longer claimed or alive are ignored. Returns the number of ids ordered.</summary>
		int Move(string playId, IReadOnlyList<uint> ids, CPos cell, bool attackMove);

		/// <summary>The claimed ids of this play that are still alive and still claimed (a play prunes its own list with it).</summary>
		IReadOnlyList<uint> Alive(string playId, IReadOnlyList<uint> ids);

		/// <summary>Gives the claimed ids back to the idle pool.</summary>
		void Release(string playId, IReadOnlyList<uint> ids);

		/// <summary>The observed economy sites right now (enemy harvesters and refineries, and R3: neutral economy).</summary>
		IReadOnlyList<PressureSite> ObservedEconomy();

		/// <summary>Resolves a site id to its current cell if it is visible or remembered (fog-honest; false = not resolvable now).</summary>
		bool TryResolve(uint actorId, out CPos cell, out bool visibleNow);
	}

	/// <summary>One play. Implementations are small and bounded: no call may cost 5 ms or more after tick 10.</summary>
	public interface IPressurePlay
	{
		/// <summary>Registry key and the ablation / learnable stem ("tank_sneak", "infantry_rush", ...).</summary>
		string Id { get; }

		/// <summary>The play's own switch (Info key and its ablation row).</summary>
		bool Enabled { get; }

		PressurePhase Phase { get; }

		/// <summary>Credits the play wants now (0 = none). The director grants min(wanted, free budget).</summary>
		int BudgetWanted(in PressureView view);

		/// <summary>The play's own trigger. True = it took the grant and is Forming or Underway.</summary>
		bool TryStart(in PressureView view, int budgetGranted, IPressureContext context);

		/// <summary>The play's own step while Forming or Underway.</summary>
		void Tick(in PressureView view, IPressureContext context);

		/// <summary>The running payoff record, read by the director each scan.</summary>
		PressurePayoff Payoff { get; }
	}
}
