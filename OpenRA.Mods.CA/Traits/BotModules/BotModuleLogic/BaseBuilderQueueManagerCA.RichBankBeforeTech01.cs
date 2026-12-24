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

using System.Collections.Generic;
using System.Linq;
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.CA.Traits
{
	// RICH-BANK-BEFORE-TECH-01 (row rich_bank_before_tech_01), the wiring of BaseBuildPlanCA.RichFirst. In build 4 game 4 the tech turn took all six free yard slots from t7403 to t10542
	// with 11,000 to 18,000 credits in the bank and every production building busy. Which types are wanted is not decided here (RichBankUpdate).
	partial class BaseBuilderQueueManagerCA
	{
		AblationLatch ablateRichBankBeforeTech;
		int richStartsSinceTech; // wanted production buildings started since the last tech building of this queue category

		bool RichBankBeforeTechOn => baseBuilder.RichBankBeforeTechArmed && !ablateRichBankBeforeTech.Off(player, AblationIds.RichBankBeforeTech01);

		/// <summary>
		/// Opens the early place when this visit wants a production building. While the core is under attack only for a lost type: the walk keeps its order then (the tech turn is closed too).
		/// The refineries that never yield (RichBankRefineryYields) are named here, so that they go first and still leave the slot when they cannot start.
		/// </summary>
		void RichBeforeTechPrepare(ProductionQueue queue, BaseBuildSnapshot s, List<ActorInfo> buildable, ActorInfo power, IBotExpansionTargetProvider law)
		{
			if (s.RichProducers == null || s.DefenceQueue || !RichBankBeforeTechOn)
				return;

			s.RichLostOnly = BaseBuilderBotModuleCA.ActiveTechGuard(baseBuilder.TechManagers)?.CoreUnderAttackNow == true;
			if (s.RichLostOnly && s.LostProducers == null)
				return;

			s.RichBeforeTech = true;
			s.RichTechTurn = RichBankCA.TechTurn(richStartsSinceTech);
			if (s.RichLostOnly)
				return;

			// The same two sources as S2: the reached field without a refinery, then the first refinery of a yard or the zone demand.
			var refinery = RefineryAheadOfPrerequisite(queue, buildable, power, s, out var due);
			if (!due && !RichBankRefineryYields(queue, law) && (baseBuilder.YardWantsFirstRefinery() || ZoneDemandAtS2(law)))
				refinery = ChooseWantedRefinery(queue, buildable, power);

			if (refinery == null)
				return;

			s.RichRefinery = refinery.Name;
			s.RichRefineryIsPlant = !baseBuilder.Info.RefineryTypes.Contains(refinery.Name);
		}

		/// <summary>Counts an ordered start. A power plant started in place of its candidate counts as neither.</summary>
		void RichBeforeTechStarted(BaseBuildSnapshot s, string started, BaseBuildStage stage, string candidate)
		{
			if (s.DefenceQueue || started != candidate || !RichBankBeforeTechOn)
				return;

			richStartsSinceTech = RichBankCA.StartsSinceTech(richStartsSinceTech,
				stage == BaseBuildStage.S8ProductionCycle && s.RichProducers != null && s.RichProducers.Contains(started),
				stage == BaseBuildStage.S5CoreOnce && baseBuilder.TechBuildings.Providers.Contains(started));
		}
	}
}
