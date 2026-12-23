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
	// MCV-FAR-FIELD-01 (USER 12-23). Off = every field at McvMinHops or more is an MCV field, also one the crawl can start toward, and crawl.start_hops keeps its configured prior, as before.
	public static partial class AblationIds
	{
		public const string McvFarField01 = "mcv_far_field_01";
	}
}
