#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version.
 */
#endregion

namespace OpenRA.Mods.CA.Traits
{
	// MCV-ABORT-FIELD-01 (Orchestrator 12-22). Off = an en-route abort parks the field for ParkTicks and the next field may be anywhere, as before.
	public static partial class AblationIds
	{
		public const string McvAbortField01 = "mcv_abort_field_01";
	}
}
