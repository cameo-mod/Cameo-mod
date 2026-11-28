#region Copyright & License Information
/**
 * Copyright (c) The OpenRA Combined Arms Developers (see CREDITS).
 * This file is part of OpenRA Combined Arms, which is free software.
 * It is made available to you under the terms of the GNU General Public License as
 * published by the Free Software Foundation, either version 3 of the License, or
 * (at your option) any later version. For more information, see COPYING.
 */
#endregion

namespace OpenRA.Mods.CA.Traits
{
	public static partial class AblationIds
	{
		// REF-YARD-01 (RCA-R03): the refinery economy rung's yard bypass and pipeline stage S2 honour an expansion yard only (the main yard keeps only its very first refinery ahead of the opening).
		// Row off = the old rule for every yard (a yard with no own refinery within RefineryYardRadiusCells skips the gate).
		public const string RefYardFix = "ref_yard_fix";
	}
}
