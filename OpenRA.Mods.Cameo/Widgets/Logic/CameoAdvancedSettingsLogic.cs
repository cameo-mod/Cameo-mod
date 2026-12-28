#region Copyright & License Information
/*
 * Copyright (c) OpenRA Developers and Contributors
 * This file is part of OpenRA, which is free software. It is made
 * available to you under the terms of the GNU General Public License
 * as published by the Free Software Foundation, either version 3 of
 * the License, or (at your option) any later version. For more
 * information, see COPYING.
 */
#endregion

using System;
using OpenRA.Mods.Common.Widgets;
using OpenRA.Mods.Common.Widgets.Logic;
using OpenRA.Widgets;

namespace OpenRA.Mods.Cameo.Widgets.Logic
{
	/// <summary>
	/// The mod's Settings > Advanced panel logic. A mod-side copy of the engine's AdvancedSettingsLogic, because the engine's
	/// InitPanel is private and cannot be extended from a mod. Every engine binding is kept as it is. Cameo-only controls
	/// include the BOT-DECISION-LOG-01 checkbox and startup settings. Keep this copy in step with the engine when the
	/// Advanced panel changes.
	/// </summary>
	public class CameoAdvancedSettingsLogic : ChromeLogic
	{
		[FluentReference]
		const string StartupCacheLimitDisabled = "startup-cache-limit-disabled";

		[FluentReference]
		const string StartupCacheLimitMiB = "startup-cache-limit-mib";

		[FluentReference]
		const string StartupCacheLimitGiB = "startup-cache-limit-gib";

		[FluentReference]
		const string StartupCacheUsage = "startup-cache-usage";

		[FluentReference]
		const string StartupCacheUnavailable = "startup-cache-unavailable";

		[FluentReference]
		const string StartupCacheUpdating = "startup-cache-updating";

		readonly ModData modData;
		readonly DebugSettings debugSettings;
		readonly GameSettings gameSettings;
		readonly ServerSettings serverSettings;
		readonly CameoDebugSettings cameoDebugSettings;
		readonly int[] startupCacheLimits = [0, 256, 512, 1024, 2048, 4096];
		string startupCacheUsageText;
		long nextCacheRefresh;
		static ServerSettings originalServerSettings;

		[ObjectCreator.UseCtor]
		public CameoAdvancedSettingsLogic(ModData modData, SettingsLogic settingsLogic, string panelID, string label)
		{
			this.modData = modData;
			debugSettings = modData.GetSettings<DebugSettings>();
			gameSettings = modData.GetSettings<GameSettings>();
			serverSettings = modData.GetSettings<ServerSettings>();
			cameoDebugSettings = modData.GetSettings<CameoDebugSettings>();
			originalServerSettings ??= serverSettings.Clone();
			settingsLogic.RegisterSettingsPanel(panelID, label, InitPanel, ResetPanel);
		}

		Func<bool> InitPanel(Widget panel)
		{
			var scrollPanel = panel.Get<ScrollPanelWidget>("SETTINGS_SCROLLPANEL");

			// Advanced
			SettingsUtils.BindCheckboxPref(panel, "NAT_DISCOVERY", serverSettings, "DiscoverNatDevices");
			SettingsUtils.BindCheckboxPref(panel, "PERFTEXT_CHECKBOX", debugSettings, "PerfText");
			SettingsUtils.BindCheckboxPref(panel, "PERFGRAPH_CHECKBOX", debugSettings, "PerfGraph");
#if CAMEO_DEV_LOGGING
			SettingsUtils.BindCheckboxPref(panel, "BOTDECISIONLOG_CHECKBOX", cameoDebugSettings, "BotDecisionLog");
#else
			// USER rule (11-14): no decision-log control in an official release. The shipped chrome carries the row, so the row is hidden here.
			panel.Get("BOTDECISIONLOG_CHECKBOX_CONTAINER").Parent.Visible = false;
#endif
			SettingsUtils.BindCheckboxPref(panel, "FETCH_NEWS_CHECKBOX", gameSettings, "FetchNews");
			SettingsUtils.BindCheckboxPref(panel, "SENDSYSINFO_CHECKBOX", debugSettings, "SendSystemInformation");
			SettingsUtils.BindCheckboxPref(panel, "CHECK_VERSION_CHECKBOX", debugSettings, "CheckVersion");
			SettingsUtils.BindCheckboxPref(panel, "ENABLE_DISCORD_SERVICE", gameSettings, "EnableDiscordService");
			SettingsUtils.BindCheckboxPref(panel, "SHOW_SHELLMAP_CHECKBOX", gameSettings, "ShowShellmap");
			SettingsUtils.BindCheckboxPref(panel, "OFFER_CRASH_RECOVERY_CHECKBOX", gameSettings, "OfferCrashRecovery");
			SettingsUtils.BindCheckboxPref(panel, "SHOW_LAUNCH_MENU_CHECKBOX", gameSettings, "ShowDeveloperLaunchMenu");
			SettingsUtils.BindCheckboxPref(panel, "SHELLMAP_ON_DEMAND_CHECKBOX", gameSettings, "LoadShellmapSpritesOnDemand");

			var forget = panel.Get<ButtonWidget>("FORGET_STARTUP_HISTORY");
			forget.IsDisabled = () => modData.LocalHistory is not { CanForget: true };
			forget.OnClick = () => ConfirmationDialogs.ButtonPrompt(modData,
				"prompt-forget-history-title", "prompt-forget-history-message",
				onConfirm: () =>
				{
					if (!modData.LocalHistory.Forget())
						ConfirmationDialogs.ButtonPrompt(modData, "prompt-forget-history-title",
							"prompt-forget-history-failed", onConfirm: () => { });
				},
				confirmText: "button-forget-startup-history",
				onCancel: () => { });

			var startupCacheLimitDropDown = panel.Get<DropDownButtonWidget>("STARTUP_CACHE_LIMIT_DROPDOWN");
			startupCacheLimitDropDown.IsDisabled = () => modData.StartupCache is { Updating: true };
			startupCacheLimitDropDown.GetText = () => GetStartupCacheLimitLabel(gameSettings.StartupCacheMiB);
			startupCacheLimitDropDown.OnMouseDown = _ => ShowStartupCacheLimitDropdown(startupCacheLimitDropDown);

			var startupCacheUsageLabel = panel.Get<LabelWidget>("STARTUP_CACHE_USAGE");
			RefreshStartupCacheUsage();
			startupCacheUsageLabel.GetText = () =>
			{
				if (Game.RunTime >= nextCacheRefresh)
					RefreshStartupCacheUsage();

				return startupCacheUsageText;
			};

			var clearStartupCacheButton = panel.Get<ButtonWidget>("CLEAR_STARTUP_CACHE");
			clearStartupCacheButton.IsDisabled = () => modData.StartupCache is not { CanClear: true };
			clearStartupCacheButton.OnClick = () =>
			{
				_ = modData.StartupCache?.ClearAsync();
				RefreshStartupCacheUsage();
			};

			var ssi = panel.Get<CheckboxWidget>("SENDSYSINFO_CHECKBOX");
			ssi.IsDisabled = () => !gameSettings.FetchNews;

			// Developer
			SettingsUtils.BindCheckboxPref(panel, "BOTDEBUG_CHECKBOX", debugSettings, "BotDebug");
			SettingsUtils.BindCheckboxPref(panel, "LUADEBUG_CHECKBOX", debugSettings, "LuaDebug");
			SettingsUtils.BindCheckboxPref(panel, "REPLAY_COMMANDS_CHECKBOX", debugSettings, "EnableDebugCommandsInReplays");
			SettingsUtils.BindCheckboxPref(panel, "CHECKUNSYNCED_CHECKBOX", debugSettings, "SyncCheckUnsyncedCode");
			SettingsUtils.BindCheckboxPref(panel, "CHECKBOTSYNC_CHECKBOX", debugSettings, "SyncCheckBotModuleCode");
			SettingsUtils.BindCheckboxPref(panel, "PERFLOGGING_CHECKBOX", debugSettings, "EnableSimulationPerfLogging");

			panel.Get("BOTDEBUG_CHECKBOX_CONTAINER").IsVisible = () => debugSettings.DisplayDeveloperSettings;
			panel.Get("CHECKUNSYNCED_CHECKBOX_CONTAINER").IsVisible = () => debugSettings.DisplayDeveloperSettings;
			panel.Get("CHECKBOTSYNC_CHECKBOX_CONTAINER").IsVisible = () => debugSettings.DisplayDeveloperSettings;
			panel.Get("LUADEBUG_CHECKBOX_CONTAINER").IsVisible = () => debugSettings.DisplayDeveloperSettings;
			panel.Get("REPLAY_COMMANDS_CHECKBOX_CONTAINER").IsVisible = () => debugSettings.DisplayDeveloperSettings;
			panel.Get("PERFLOGGING_CHECKBOX_CONTAINER").IsVisible = () => debugSettings.DisplayDeveloperSettings;
			panel.Get("DEBUG_HIDDEN_CONTAINER").IsVisible = () => !debugSettings.DisplayDeveloperSettings;

			SettingsUtils.AdjustSettingsScrollPanelLayout(scrollPanel);

			return () => serverSettings.DiscoverNatDevices != originalServerSettings.DiscoverNatDevices;
		}

		Action ResetPanel(Widget panel)
		{
			var defaultDebugSettings = new DebugSettings();
			var defaultServerSettings = new ServerSettings();
			var defaultGameSettings = new GameSettings();
			var defaultCameoDebugSettings = new CameoDebugSettings();

			return () =>
			{
				serverSettings.DiscoverNatDevices = defaultServerSettings.DiscoverNatDevices;
				debugSettings.PerfText = defaultDebugSettings.PerfText;
				debugSettings.PerfGraph = defaultDebugSettings.PerfGraph;
				debugSettings.SyncCheckUnsyncedCode = defaultDebugSettings.SyncCheckUnsyncedCode;
				debugSettings.SyncCheckBotModuleCode = defaultDebugSettings.SyncCheckBotModuleCode;
				debugSettings.BotDebug = defaultDebugSettings.BotDebug;
				debugSettings.LuaDebug = defaultDebugSettings.LuaDebug;
				debugSettings.SendSystemInformation = defaultDebugSettings.SendSystemInformation;
				debugSettings.CheckVersion = defaultDebugSettings.CheckVersion;
				debugSettings.EnableDebugCommandsInReplays = defaultDebugSettings.EnableDebugCommandsInReplays;
				debugSettings.EnableSimulationPerfLogging = defaultDebugSettings.EnableSimulationPerfLogging;
				cameoDebugSettings.BotDecisionLog = defaultCameoDebugSettings.BotDecisionLog;
				gameSettings.EnableDiscordService = defaultGameSettings.EnableDiscordService;
				gameSettings.ShowShellmap = defaultGameSettings.ShowShellmap;
				gameSettings.StartupCacheMiB = defaultGameSettings.StartupCacheMiB;
				gameSettings.OfferCrashRecovery = defaultGameSettings.OfferCrashRecovery;
				gameSettings.ShowDeveloperLaunchMenu = defaultGameSettings.ShowDeveloperLaunchMenu;
				gameSettings.LoadShellmapSpritesOnDemand = defaultGameSettings.LoadShellmapSpritesOnDemand;
				_ = modData.StartupCache?.SetLimitAsync(gameSettings.StartupCacheMiB);
				RefreshStartupCacheUsage();
			};
		}

		void ShowStartupCacheLimitDropdown(DropDownButtonWidget dropdown)
		{
			ScrollItemWidget SetupItem(int limitMiB, ScrollItemWidget itemTemplate)
			{
				var item = ScrollItemWidget.Setup(itemTemplate,
					() => gameSettings.StartupCacheMiB == limitMiB,
					() =>
					{
						gameSettings.StartupCacheMiB = limitMiB;
						_ = modData.StartupCache?.SetLimitAsync(limitMiB);
						RefreshStartupCacheUsage();
					});

				item.Get<LabelWidget>("LABEL").GetText = () => GetStartupCacheLimitLabel(limitMiB);
				return item;
			}

			dropdown.ShowDropDown("LABEL_DROPDOWN_TEMPLATE", 500, startupCacheLimits, SetupItem);
		}

		static string GetStartupCacheLimitLabel(int limitMiB)
		{
			if (limitMiB <= 0)
				return FluentProvider.GetMessage(StartupCacheLimitDisabled);

			if (limitMiB % 1024 == 0)
				return FluentProvider.GetMessage(StartupCacheLimitGiB, "gib", limitMiB / 1024);

			return FluentProvider.GetMessage(StartupCacheLimitMiB, "mib", limitMiB);
		}

		void RefreshStartupCacheUsage()
		{
			var startupCache = modData.StartupCache;
			if (startupCache is { Updating: true })
			{
				nextCacheRefresh = Game.RunTime + 100;
				startupCacheUsageText = FluentProvider.GetMessage(StartupCacheUpdating);
				return;
			}

			nextCacheRefresh = Game.RunTime + 500;
			startupCacheUsageText = startupCache is not { Available: true }
				? FluentProvider.GetMessage(StartupCacheUnavailable)
				: FluentProvider.GetMessage(StartupCacheUsage, "usage", $"{startupCache.Size / 1048576d:0.0} MiB");
		}
	}
}
