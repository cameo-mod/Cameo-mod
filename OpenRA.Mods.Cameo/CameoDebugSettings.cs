#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License,
 * either version 3 of the License, or (at your option) any later version.
 * For more information, see COPYING.
 */
#endregion

namespace OpenRA.Mods.Cameo
{
	/// <summary>
	/// BOT-DECISION-LOG-01 host-local settings, persisted in settings.yaml under the CameoDebug node.
	/// Local only: the engine never syncs SettingsModule values, so these do not enter lobby or order sync.
	/// DEV defaults on. The host reads BotDecisionLog once at game start.
	/// Defined here instead of in the engine's DebugSettings, so no engine change is needed.
	/// </summary>
	[SettingsModule.YamlNode("CameoDebug", shared: true)]
	public sealed class CameoDebugSettings : SettingsModule
	{
		[Desc("Log bot decisions to a JSONL file per game. Host only. Read once at game start.")]
#if CAMEO_DEV_LOGGING
		public bool BotDecisionLog = true;
#else
		public bool BotDecisionLog = false;
#endif
	}
#if CAMEO_DEV_LOGGING
	// Accessed during mod filesystem initialization, once per process; later setting changes need restart.
	public static class LoadBaselineProcessConsent
	{
		public static readonly bool Enabled;
		static LoadBaselineProcessConsent() => Enabled = Game.Settings?.GetOrCreate<CameoDebugSettings>(null)?.BotDecisionLog ?? false;
	}
#endif
}
