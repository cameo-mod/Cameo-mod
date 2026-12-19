#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more
 * information, see COPYING.
 */
#endregion

namespace OpenRA.Mods.Cameo.Traits.BotModules
{
	/// <summary>
	/// LEARN_COUNCIL step 6 (design 02 sections 4.5 and 6, design 01 5.3, contract 13): the starting values of C's kernel. SHADOW ONLY: nothing in
	/// the game reads C yet; tools/ai/learn_council_bc.py (C_H_PM, C_DELTA_F, C_DELTA_S, C_DELTA_E) is the offline fitter and the only reader today.
	/// The priors are mirrored here so the registry owner names the C# side of C, as LearnCouncilR does for R.
	///  - k = max(0, 1000 - RoundHalfAway(1000 x d, h)) with d in permille of a map unit (Orchestrator ruling 2, 12-19: h = 1000 gives 1000 - d,
	///    h = 500 gives contract 13's 1000 - 2d; one formula).
	///  - d = sum |phi_q - phi_r| + DeltaF x [own differs] + DeltaS x [style differs] + DeltaE x (1 - enemy share overlap).
	///  - DeltaF + DeltaS + DeltaE &lt; H, so the identity terms alone never zero a weight (rulings 01 Q5: identities add distance, never a filter).
	/// learn.c.h (rank 413) and learn.c.delta_f / delta_s / delta_e (ranks 414 / 415 / 416) are frozen until the training gate. Integers only.
	/// </summary>
	public static class LearnCouncilC
	{
		/// <summary>learn.c.h (rank 413): the kernel bandwidth in permille of a map unit, starting value 2000.</summary>
		public const int HPrior = 2000;

		/// <summary>learn.c.h safety bounds (Orchestrator 12-19): 1000..8000, never learned past; the fitter refuses values outside.</summary>
		public const int HMin = 1000;
		public const int HMax = 8000;

		/// <summary>learn.c.delta_f / delta_s / delta_e safety bound (Orchestrator 12-19): 0..1000 each, and their sum stays below h.</summary>
		public const int DeltaMax = 1000;

		/// <summary>learn.c.delta_f (rank 414): the distance of an own-faction mismatch in permille, starting value 250.</summary>
		public const int DeltaFPrior = 250;

		/// <summary>learn.c.delta_s (rank 415): the distance of an observed-style mismatch in permille, starting value 250.</summary>
		public const int DeltaSPrior = 250;

		/// <summary>learn.c.delta_e (rank 416): a full enemy mismatch in permille (x 1 - share overlap), starting value 250.</summary>
		public const int DeltaEPrior = 250;
	}
}
