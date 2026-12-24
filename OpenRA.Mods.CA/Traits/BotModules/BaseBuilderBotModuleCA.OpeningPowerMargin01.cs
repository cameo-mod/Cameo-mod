#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of the License,
 * or (at your option) any later version. For more information, see COPYING.
 */
#endregion

using OpenRA.Mods.Common.Traits;
using OpenRA.Support;
using OpenRA.Traits;

namespace OpenRA.Mods.CA.Traits
{
	public partial class BaseBuilderBotModuleCA
	{
		AblationLatch ablateOpeningPowerMargin01;
		bool openingPowerMarginFinished;
		bool openingPowerMarginContext;
		bool openingPowerMarginFirstPlant;
		string openingPowerMarginNextItem;
		long openingPowerMarginNextDrain;
		string openingPowerMarginPhase = "inactive";

		internal bool OpeningPowerMargin01Armed => Info.OpeningPowerMargin01 && switchesActive && PowerTargetArmed
			&& !ablateOpeningPowerMargin01.Off(player, AblationIds.OpeningPowerMargin01);
		internal bool OpeningPowerMargin01Active => OpeningPowerMargin01Armed && openingPowerMarginContext && !openingPowerMarginFinished;
		internal bool OpeningPowerMargin01FirstPlant => OpeningPowerMargin01Active && openingPowerMarginFirstPlant;
		internal bool OpeningPowerMargin01Finished => openingPowerMarginFinished;
		int OpeningPowerMargin01EffectiveMargin => OpeningPowerMargin01Active ? 0 : powerTargetMargin;
		int OpeningPowerMargin01MinimumMargin => OpeningPowerMargin01Active ? 0 : PowerArbiter.HardFloorMargin;

		internal void OpeningPowerMargin01ResetContext()
		{
			openingPowerMarginContext = false;
			openingPowerMarginFirstPlant = false;
			openingPowerMarginNextItem = null;
			openingPowerMarginNextDrain = 0;
			if (!openingPowerMarginFinished)
				openingPowerMarginPhase = "inactive";
		}

		internal void OpeningPowerMargin01SetContext(string nextItem, long nextDrain, bool firstPowerPlant)
		{
			if (!OpeningPowerMargin01Armed || openingPowerMarginFinished)
				return;

			openingPowerMarginContext = true;
			openingPowerMarginNextItem = nextItem;
			openingPowerMarginNextDrain = System.Math.Max(0, nextDrain);
			openingPowerMarginFirstPlant = firstPowerPlant;
			openingPowerMarginPhase = "opening";
		}

		internal void OpeningPowerMargin01FactoryPresent()
		{
			if (Info.VehiclesFactoryTypes.Count == 0)
				return;

			openingPowerMarginFinished = true;
			openingPowerMarginContext = false;
			openingPowerMarginFirstPlant = false;
			openingPowerMarginPhase = "factory_started";
		}

		internal void OpeningPowerMargin01NoteStarted(string item)
		{
			if (!OpeningPowerMargin01Armed)
				return;

			if (Info.VehiclesFactoryTypes.Contains(item))
			{
				OpeningPowerMargin01FactoryPresent();
				return;
			}

			if (Info.PowerTypes.Contains(item))
				openingPowerMarginFirstPlant = false;

			if (item == openingPowerMarginNextItem)
				openingPowerMarginNextDrain = 0;
		}

		internal static bool OpeningPowerMargin01StageEnded(int now, int limit, int yards) =>
			now >= limit || yards > 1;

		internal void OpeningPowerMargin01Inactive(int now, int yards)
		{
			if (OpeningPowerMargin01StageEnded(now, Info.OpeningStandardMaxTicks, yards))
				openingPowerMarginFinished = true;

			OpeningPowerMargin01ResetContext();
			openingPowerMarginPhase = openingPowerMarginFinished ? "stage_closed" : "paused";
		}

		internal void OpeningPowerMargin01ListFinished()
		{
			if (OpeningPowerMargin01Armed && Info.VehiclesFactoryTypes.Count == 0)
			{
				openingPowerMarginFinished = true;
				openingPowerMarginContext = false;
				openingPowerMarginFirstPlant = false;
				openingPowerMarginPhase = "opening_list_finished";
			}
		}

		long OpeningPowerMargin01Demand(long demand, string candidateName = null)
		{
			if (!OpeningPowerMargin01Active || candidateName == openingPowerMarginNextItem || openingPowerMarginNextDrain <= 0)
				return demand;

			return demand > long.MaxValue - openingPowerMarginNextDrain ? long.MaxValue : demand + openingPowerMarginNextDrain;
		}

		// Also with no open step left (every later step needs the plant, or the power step timed out): the zero margin alone would refuse the first plant for ever.
		internal static bool OpeningPowerMargin01FirstPlantDue(OpeningRole next, int plants) =>
			plants == 0 && next is OpeningRole.Power or OpeningRole.None;

		internal static bool OpeningPowerMargin01MayBypassFirstPlant(bool firstPowerPlant, bool hardFloorPlantIssued) =>
			firstPowerPlant && !hardFloorPlantIssued;

		internal static long OpeningPowerMargin01TargetForState(long demand, int factorPermille, int powerTargetMargin, bool openingActive) =>
			PowerArbiter.HardFloorTarget(demand, factorPermille, openingActive ? 0 : powerTargetMargin,
				openingActive ? 0 : PowerArbiter.HardFloorMargin);

		internal long OpeningPowerMargin01Target(long demand) =>
			OpeningPowerMargin01TargetForState(demand, powerTargetFactorPermille, powerTargetMargin, OpeningPowerMargin01Active);

		internal bool OpeningPowerMargin01AtOrBelow(long supply, long demand) =>
			PowerArbiter.HardFloorAtOrBelow(supply, OpeningPowerMargin01Demand(demand), powerTargetFactorPermille,
				OpeningPowerMargin01EffectiveMargin, OpeningPowerMargin01MinimumMargin);

		internal bool OpeningPowerMargin01Admits(long supply, long demand, long candidateSupply, long candidateDemand, string candidateName = null) =>
			PowerArbiter.HardFloorAdmits(supply, OpeningPowerMargin01Demand(demand, candidateName), candidateSupply, candidateDemand,
				powerTargetFactorPermille, OpeningPowerMargin01EffectiveMargin, OpeningPowerMargin01MinimumMargin);

		internal bool OpeningPowerMargin01Improves(long supply, long demand, long candidateSupply, long candidateDemand,
			string candidateName = null, bool allowAtTarget = false) =>
			PowerArbiter.HardFloorImproves(supply, OpeningPowerMargin01Demand(demand, candidateName), candidateSupply, candidateDemand,
				powerTargetFactorPermille, OpeningPowerMargin01EffectiveMargin, OpeningPowerMargin01MinimumMargin, allowAtTarget);

		[System.Diagnostics.Conditional("CAMEO_DEV_LOGGING")]
		internal void OpeningPowerMargin01Observed(ProductionQueue queue)
		{
#if CAMEO_DEV_LOGGING
			if (!OpeningPowerMargin01Armed || !CameoTelemetry.Enabled(world))
				return;

			RefreshHardFloorCensus();
			var demand = hardFloorReservedDrain <= long.MaxValue - hardFloorDemand ? hardFloorDemand + hardFloorReservedDrain : long.MaxValue;
			var margin = OpeningPowerMargin01Active ? 0 : System.Math.Max(PowerArbiter.HardFloorMargin, powerTargetMargin);
			Log.Write("debug", $"AI ({player.ClientIndex}): opening_power_margin tick={world.WorldTick} queue={queue.Info.Type} "
				+ $"supply={hardFloorSupply} demand={demand} next_drain={(OpeningPowerMargin01Active ? openingPowerMarginNextDrain : 0)} "
				+ $"margin={margin} phase={openingPowerMarginPhase}");
#endif
		}
	}
}
