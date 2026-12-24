#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

using OpenRA.Mods.CA.Traits;
using OpenRA.Mods.Common.Traits;

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	// CRAWL-REACH-03 (row crawl_parity_production_exempt, capability; PT1218 finding 4: the army-parity gate refused the crawl 7 + 6 times with "army parity team 12<57" and production stayed 5-15 cells
	// from the yard, while the USER had production 26-29 cells forward by 3 minutes). The gate (e) holds an optional link back because a crawl "starves the army it needs"; but a link that IS a
	// production building is the cure for a small army, and the circle (small army -> no production link -> small army) never opened. With the row on, gate (e) does not apply to a link that adds production
	// (any ProductionInfo, by trait, never by name). The other gates (route farmed, aim unscouted, contested front, the F3 pace) still judge the link; F1's scored pick already spends on production only
	// with the economy headroom open (or when nothing else is legal). The exemption holds nothing and needs no exit: it only lets a link through. It is flagged like the cover exemption (the floor
	// is not credited with a parity pass it did not decide) and logged as class_exempt in the admission row.
	public partial class ExpansionPlannerBotModule
	{
		AblationLatch ablateCrawlParityProduction;

		bool CrawlParityProductionExemptOn => Info.CrawlParityProductionExempt && Info.UseCrawlSafety && !ablateCrawlParityProduction.Off(player, AblationIds.CrawlParityProductionExempt);

		// True when the last safety plan let a production link past gate (e) by class (DEV row field class_exempt).
		bool parityClassExempt;

		/// <summary>Pure: gate (e) does not apply to this link: the row is on and the link adds a production queue.</summary>
		internal static bool ParityExemptsLink(bool rowOn, bool linkAddsProduction) => rowOn && linkAddsProduction;

		// Production by trait: a link that carries a Production trait adds queue capacity. No link (null) adds none.
		static bool LinkAddsProduction(ActorInfo link) => link != null && link.HasTraitInfo<ProductionInfo>();
	}
}
