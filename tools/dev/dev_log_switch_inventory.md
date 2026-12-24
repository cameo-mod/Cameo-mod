# DEV-LOG-SWITCH-01 implementation inventory

Base d0363089. The DEV world trait captures the Advanced preference once before installing writers. The legacy installer only handles other manifests. Both use CameoTelemetry, keyed weakly by World. A fresh profile defaults on. An explicit CameoDebug.BotDecisionLog=False or saved off value wins at the next world. UI and package verification read the live setting separately.

| Producer family | Gate before output |
| --- | --- |
| Decision, flight, engagement, mission, context, passive and tech CSV | CameoDevLogSinkInstaller skips construction and releases pending decision sources. Null hub prevents writer creation. The assembly-load marker remains for boot verification. |
| Match, situation, placement, insurance, player, memory, economy, truth, MCV health, LearnAll, read proof, raid and squad sites | DEV WorldLoaded checks Sink.Enabled. The income tick also checks the snapshot. No gating of learning or insurance payments. |
| Infantry rejects, unit_roll (AdmitOne, CapturerRearm, CoreFocus, FirstCopyDue, GatesUp, PendingStream, UnitEffect, pick, census, tech lean), unit_pick_trace | InfantryRejectLogOn before diagnostic formatting and enumeration. CSV writer created on first enqueue. |
| Army duty trace, RaidHarv, TechLogCA | DEV trace checks before collecting optional duty evidence. RaidLogSinkOrNull and TechLogOn check the hub before row construction. Real leases, raid policy and tech decisions remain live. |
| Direct match debug, adaptive-speed diagnostics, DEV bonus receipt and mod perf | DEV snapshot before write arguments. Mixed methods retain gameplay, cash and scheduling. Frans caller guards precede params construction. |
| Independent | Engine SimAggregator, MoveSearchMetrics and FrameProbe retain their switches. Startup and server configuration, rules validation, operational errors and engine UI notifications remain independent. |

## Shared source rows from inventory 02

Only DEV code references the snapshot. Shared helpers retain their Release contracts. A null hub channel prevents writes even when a caller must still construct gameplay data.

| Source | Boundary or reason for retention |
| --- | --- |
| `OpenRA.Mods.CA/Traits/BotModules/BotModuleLogic/BaseBuilderOpeningFirstCombatLog.cs` | Hub decisions enabled before first combat record |
| `OpenRA.Mods.CA/Traits/BotModules/BotModuleLogic/BaseBuilderOpeningLogCA.cs` | OpeningLogOn uses hub decisions |
| `OpenRA.Mods.CA/Traits/BotModules/BotModuleLogic/BaseBuilderQueueManagerCA.PlaceAnywhere01.cs` | Decision sink null or disabled returns before emission |
| `OpenRA.Mods.CA/Traits/BotModules/BotModuleLogic/BaseBuilderQueueManagerCA.ProdCap01.cs` | Decision sink null or disabled returns before emission |
| `OpenRA.Mods.CA/Traits/BotModules/BotModuleLogic/BaseBuilderQueueManagerCA.QueueBusy01.cs` | Decision sink null or disabled returns before emission |
| `OpenRA.Mods.CA/Traits/BotModules/BotModuleLogic/BotCensusFile.cs` | Census load warning and mismatch are validation failures outside match telemetry |
| `OpenRA.Mods.CA/Traits/BotModules/BotModuleLogic/CrawlDecisionLog.cs` | Active checks hub decisions |
| `OpenRA.Mods.CA/Traits/BotModules/BotModuleLogic/DiagnosticEmitSchedule.cs` | Pure scheduling helper with no writer |
| `OpenRA.Mods.CA/Traits/BotModules/BotModuleLogic/TechLogCA.cs` | Pure prereq and throttle helpers called under TechLogOn in BaseBuilderQueueManagerCA |
| `OpenRA.Mods.CA/Traits/BotModules/SquadManagerBotModuleCA.AllInAhead.cs` | DiagnosticWriter returns null before passive channel creation via DiagnosticSinkEnabled in Stalemate |
| `OpenRA.Mods.CA/Traits/BotModules/SquadManagerBotModuleCA.DecisionLog.cs` | DecisionLogOn checks decisionHub.Decisions.Enabled |
| `OpenRA.Mods.CA/Traits/BotModules/SquadManagerBotModuleCA.DefendOne.cs` | DiagnosticWriter returns null before passive channel creation via DiagnosticSinkEnabled in Stalemate |
| `OpenRA.Mods.CA/Traits/BotModules/SquadManagerBotModuleCA.DefendTwo.cs` | DiagnosticWriter returns null before passive channel creation via DiagnosticSinkEnabled in Stalemate |
| `OpenRA.Mods.CA/Traits/BotModules/SquadManagerBotModuleCA.GuardFloor.cs` | DiagnosticWriter returns null before passive channel creation via DiagnosticSinkEnabled in Stalemate |
| `OpenRA.Mods.CA/Traits/BotModules/SquadManagerBotModuleCA.GuardLend.cs` | DiagnosticWriter returns null before passive channel creation via DiagnosticSinkEnabled in Stalemate |
| `OpenRA.Mods.CA/Traits/BotModules/SquadManagerBotModuleCA.HuntFollow.cs` | DiagnosticWriter returns null before passive channel creation via DiagnosticSinkEnabled in Stalemate |
| `OpenRA.Mods.CA/Traits/BotModules/SquadManagerBotModuleCA.LatePushBars.cs` | DiagnosticWriter returns null before passive channel creation via DiagnosticSinkEnabled in Stalemate |
| `OpenRA.Mods.CA/Traits/BotModules/SquadManagerBotModuleCA.LatePushP2.cs` | DiagnosticWriter returns null before passive channel creation via DiagnosticSinkEnabled in Stalemate |
| `OpenRA.Mods.CA/Traits/BotModules/SquadManagerBotModuleCA.RaidLog01.cs` | DecisionLogOn checks decisionHub.Decisions.Enabled |
| `OpenRA.Mods.CA/Traits/BotModules/SquadManagerBotModuleCA.RankEnforce.cs` | DecisionLogOn checks decisionHub.Decisions.Enabled |
| `OpenRA.Mods.CA/Traits/BotModules/SquadManagerBotModuleCA.StalemateScout.cs` | DiagnosticWriter returns null before passive channel creation via DiagnosticSinkEnabled in Stalemate |
| `OpenRA.Mods.CA/Traits/BotModules/SquadManagerBotModuleCA.StatesMicro.cs` | DiagnosticWriter returns null before passive channel creation via DiagnosticSinkEnabled in Stalemate |
| `OpenRA.Mods.CA/Traits/BotModules/SquadManagerBotModuleCA.TeamDecisionLog.cs` | DecisionLogOn checks decisionHub.Decisions.Enabled |
| `OpenRA.Mods.CA/Traits/BotModules/SquadManagerBotModuleCA.V07Defend.cs` | DiagnosticWriter returns null before passive channel creation via DiagnosticSinkEnabled in Stalemate |
| `OpenRA.Mods.CA/Traits/BotModules/UnitBuilderBotModuleCA.Outmatch01.cs` | Decision sink null or disabled returns before emission |
| `OpenRA.Mods.Cameo/Traits/AdaptiveGameSpeedHost.cs` | DEV diag property checks the world snapshot before channel setup and LogDiag |
| `OpenRA.Mods.Cameo/Traits/AiEngagementLogWriter.cs` | Sink.Enabled before engagement output |
| `OpenRA.Mods.Cameo/Traits/AiMissionLogWriter.cs` | DEV mission trait starts from Sink.Enabled |
| `OpenRA.Mods.Cameo/Traits/AiPlacementLogWriter.cs` | DEV placement trait starts from Sink.Enabled |
| `OpenRA.Mods.Cameo/Traits/AiSituationLogWriter.cs` | DEV situation trait marks written on disabled hub |
| `OpenRA.Mods.Cameo/Traits/BotModules/BotModuleFieldDump.cs` | Explicit environment opt-in ruleset field dump before World exists |
| `OpenRA.Mods.Cameo/Traits/BotModules/BotRoleSets.cs` | Opt-in ruleset role diagnostics before World exists |
| `OpenRA.Mods.Cameo/Traits/BotModules/BotUnitRoles.cs` | Opt-in ruleset role diagnostics before World exists |
| `OpenRA.Mods.Cameo/Traits/BotModules/BuildQueueDecisionObserver.cs` | ObservesQueueTransitions checks hub decisions |
| `OpenRA.Mods.Cameo/Traits/BotModules/CombatVetoBotModule.cs` | Mission attempt bookkeeping must run. BotMissionLog checks Sink.Enabled before detach and serialization |
| `OpenRA.Mods.Cameo/Traits/BotModules/FightThresholdsBotModule.cs` | Invalid learning input warning is an error path |
| `OpenRA.Mods.Cameo/Traits/BotModules/GarrisonContestBotModule.Flank.cs` | Checks decisionHub.Decisions.Enabled |
| `OpenRA.Mods.Cameo/Traits/BotModules/SupportPowerSliceBotModule.DecisionLog.cs` | Checks decisionHub.Decisions.Enabled |
| `OpenRA.Mods.Cameo/Traits/InsuranceTelemetry.cs` | Hub Sink.Enabled before payout telemetry |
| `OpenRA.Mods.Cameo/Traits/World/SuperweaponPlugLimit.cs` | Plug validation diagnostics report invalid rules |
| `OpenRA.Mods.Fransbot/Traits/FransCommandBidBotModule.cs` | DEV caller guard before params array plus Conditional on FransBotLog.BotDebug |

## Outstanding slot checks

Compare Release compiler output with d0363089, run the snapshot fixture and both flavours of source pins, and compare fresh, saved-off and runner-off profiles. Check host and replay, game-over and disposal, sequential and overlapping worlds, logs and CSV absence when off, unchanged probe signals, orders, RNG and training. Measure disabled allocations and tick time after tick 10. Static review cannot establish compiled parity.
