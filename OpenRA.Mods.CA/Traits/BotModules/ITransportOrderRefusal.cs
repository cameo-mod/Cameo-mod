#region Copyright & License Information
/*
 * Copyright (c) The OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion


namespace OpenRA.Mods.CA.Traits
{
	/// <summary>Receives a terminal refusal of an armed entry or approach order for one member of its original group.</summary>
	public interface ITransportOrderRefusal
	{
		void TransportOrderRefused(Actor unit);
	}
}
