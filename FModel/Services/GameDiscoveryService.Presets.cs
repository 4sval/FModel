using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using CUE4Parse.UE4.Versions;
using Serilog;
using static CUE4Parse.UE4.Versions.EGame;

namespace FModel.Services;

public static partial class GameDiscoveryService
{
    private static EGame? DetectCustomVersion(DirectoryInfo project, bool cooked, int? steamId)
    {
        if (steamId.HasValue)
        {
            foreach (ref readonly var preset in _presets.AsSpan())
            {
                if (preset.SteamId == steamId)
                    return preset.Version;
            }
        }

        foreach (ref readonly var preset in _presets.AsSpan())
        {
            if (!project.Name.Equals(preset.Project, StringComparison.OrdinalIgnoreCase))
                continue;

            if (preset.Executable == null)
                return preset.Version;

            var root = cooked ? project.Parent : project;
            if (root == null)
                continue;

            var binaries = Path.Combine(root.FullName, "Binaries");
            if (!Directory.Exists(binaries))
                continue;

            foreach (var folder in Directory.EnumerateDirectories(binaries, "*", _folderOptions))
            {
                if (File.Exists(Path.Combine(folder, preset.Executable)))
                    return preset.Version;
            }
        }

        return null;
    }

    private readonly record struct AndroidPreset(EGame Version, params string[] Packages);

    // Drop the APK into https://sisik.eu/apk-tool and copy the "Package name"
    // For XAPK files, extract the base APK first
    private static readonly AndroidPreset[] _androidPresets =
    [
        new(GAME_ApexLegendsMobile, "com.ea.gp.apexlegendsmobilefps"),
        new(GAME_ArcheAgeWar, "com.kakaogames.aaw"),
        new(GAME_ArenaBreakoutMobile, "com.proximabeta.mf.uamo"),
        new(GAME_AshEchoes, "com.noctuagames.android.ashechoes"),
        new(GAME_AssaultFireFuture, "com.tencent.tmgp.nz"),
        new(GAME_ChasingKaleidoRIDER, "com.fizzglee.rider", "com.tencent.rider"),
        new(GAME_CrystalOfAtlan, "astrum.ent.crystalofatlan", "com.crystal.usad"),
        new(GAME_DeltaForceMobile, "com.garena.game.df", "com.proxima.dfm"),
        new(GAME_DreamStar, "com.tencent.letsgo"),
        new(GAME_Farlight84, "com.miraclegames.farlight84", "com.farlightgames.farlight84.gray"),
        new(GAME_GameForPeace, "com.tencent.tmgp.pubgmhd"),
        new(GAME_GangstarMirageCity, "com.levelinfinite.gst"),
        new(GAME_HonorofKingsWorld, "com.tencent.ngr", "com.levelinfinite.hokworld"),
        new(GAME_LordOfMysteries, "com.tzyz.gmzz"),
        new(GAME_MongilStarDive, "com.netmarble.monster2"),
        new(GAME_MonsterHunterOutlanders, "com.garena.game.mho", "com.tencent.mhadv"),
        new(GAME_NeedForSpeedMobile, "com.tencent.nfsonline"),
        new(GAME_NiNoKuniCrossWorlds, "com.netmarble.enn"),
        new(GAME_OctopathTravelerCoTC, "com.netease.octopath.sea"),
        new(GAME_OnePieceAmbition, "com.tencent.hhw"),
        new(GAME_OperationApocalypse, "com.sssgame.ch"),
        new(GAME_Overhit, "com.nexon.overhit.global"),
        new(GAME_PUBGMobile, "com.tencent.ig"),
        new(GAME_PUBGNewState, "com.pubg.newstate"),
        new(GAME_RacingMaster, "com.netease.dfjsna", "com.netease.dfjssea"),
        new(GAME_Raven2, "com.netmarble.raven2"),
        new(GAME_RocoKingdomWorld, "com.tencent.nrc"),
        new(GAME_SilverPalace, "com.elementagames.silverpalace.google"),
        new(GAME_SleeplessWilds, "com.zealorygames.sleeplesswilds"),
        new(GAME_TorchlightInfinite, "com.xd.TLglobal"),
        new(GAME_TowerOfFantasy, "com.levelinfinite.hotta.gp"),
        new(GAME_Undawn, "com.garena.game.lmjx", "com.tencent.cosjp", "com.tencent.cosna", "com.tencent.cosg"),
        new(GAME_ValorantSource, "com.tencent.tmgp.codev"),
        new(GAME_WutheringWaves, "com.kurogame.wutheringwaves.global"),
        new(GAME_Zeus, "com.com2us.es.android.google.kr.normal"),
    ];

    private readonly record struct Preset(EGame Version, int? SteamId, string Project = null, string Executable = null);

    // Read this before adding:
    //
    // - Add presets alphabetically with the Steam app ID or null for non Steam games
    // - For example, if the path is D:\Games\Borderlands 3\OakGame\Content\Paks, set Project to "OakGame"
    // - If games share a project folder name, use the executable filename to tell them apart
    //      For "OakGame\Binaries\Win64\Borderlands3.exe", set Executable to "Borderlands3.exe"
    private static readonly Preset[] _presets =
    [
        new(GAME_2XKO, null, "Lion"),
        new(GAME_3on3FreeStyleRebound, 1292630, "DoubleClutch"),
        new(GAME_Abzu, 384190, "AbzuGame"),
        new(GAME_AceCombat7, 502500, "Ace7Game"),
        new(GAME_AceCombat8WingsofTheve, 2288340, "Game", "AceCombat8.exe"),
        new(GAME_Aion2, 3393110, "Aion2"),
        new(GAME_AliensFireteamElite2, 3448650, "AFE2"),
        new(GAME_AmericanArmy3, 13140, "AA3Game"),
        new(GAME_APBReloaded, 113400, "APBGame"),
        new(GAME_ArcheAgeChronicles, 3218230),
        new(GAME_ArcRaiders, 1808500, "PioneerGame"),
        new(GAME_ArenaBreakoutInfinite, 2073620, "ABInfinite"),
        new(GAME_ArenaBreakoutInfinite, null, "UAGame"),
        new(GAME_ARKSurvivalAscended, 2399830, "ShooterGame", "ArkAscended.exe"),
        new(GAME_ArkSurvivalEvolved, 346110, "ShooterGame", "ShooterGame.exe"),
        new(GAME_AshEchoes, 3068700),
        new(GAME_Ashen, 649950, "Ashen"),
        new(GAME_AshesOfCreation, 4124950, "AOC"),
        new(GAME_AvaGlobal, 1473480, "avaGame"),
        new(GAME_Avowed, 2457220, "Alabama"),
        new(GAME_AWayOut, 1222700, "Haze1"),
        new(GAME_Back4Blood, 924970, "Gobi"),
        new(GAME_BigRumbleBoxingCreedChampions, 1278170, "RM"),
        new(GAME_BlackMythWukong, 2358720, "b1"),
        new(GAME_BlackStigma, 1277530, "Stigma"),
        new(GAME_BladeAndSoul, null, "BNSR"),
        new(GAME_BloodBowl3, 1016950, "BB3"),
        new(GAME_BlueProtocol, 2139230),
        new(GAME_Borderlands3, 397540, "OakGame", "Borderlands3.exe"),
        new(GAME_Borderlands4, 1285190, "OakGame", "Borderlands4.exe"),
        new(GAME_Brickadia, 2199420, "Brickadia"),
        new(GAME_Bringer, null, "FY", "FY-Win64-Shipping.exe"),
        new(GAME_CenturyAgeofAshes, 918570, "Century"),
        new(GAME_CinderCity, 4651830, "LLL"),
        new(GAME_CodeVein, 678960, "CodeVein"),
        new(GAME_CodeVein2, 2362060, "CodeVein2"),
        new(GAME_ConanExilesEnhanced, 440900, "ConanSandbox"),
        new(GAME_CrystalOfAtlan, 3839850),
        new(GAME_DarkPicturesAnthologyHouseOfAshes, 1281590, "SMG025"),
        new(GAME_DarkPicturesAnthologyLittleHope, 1194630, "SMG024"),
        new(GAME_DarkPicturesAnthologyManofMedan, 939850, "SMG019"),
        new(GAME_DarkPicturesAnthologyTheDevilinMe, 1567020, "SMG028"),
        new(GAME_Dauntless, 331370, "Archon"),
        new(GAME_DaysGone, 1259420, "BendGame"),
        new(GAME_DeadByDaylight, 381210, "DeadByDaylight"),
        new(GAME_DeadIsland2, 934700, "DeadIsland"),
        new(GAME_DeadzoneRogue, 3228590, "Valhalla"),
        new(GAME_DeadzoneRogue2, 4465790, "Oak"),
        new(GAME_DeltaForce, 2507950, "DeltaForce"),
        new(GAME_DestroyAllHumans2Reprobed, 1266700, "DH2"),
        new(GAME_Directive8020, 2255370, "SMG029UE5"),
        new(GAME_DirtyBomb, 333930, "ShooterGame", "ShooterGame-Win64-Shipping.exe"),
        new(GAME_Dishonored, 205100, "DishonoredGame"),
        new(GAME_DragonQuestXI, 742120, "Game", "DRAGON QUEST XI.exe"),
        new(GAME_DragonSwordAwakening, 4570720, "DS"),
        new(GAME_DuetNightAbyss, 3950020, "EM"),
        new(GAME_DuneAwakening, 1172710, "DuneSandbox"),
        new(GAME_eBaseballProSpirit, 4128400),
        new(GAME_EmbersofTheUncrowned, 3767660, "ProjectNP"),
        new(GAME_Empulse, 4323990, "Orion"),
        new(GAME_Enginefall, 2437390, "Coltrane"),
        new(GAME_EtheriaRestart, 2084970, "GameUE_cpp"),
        new(GAME_EvilWest, 1065310, "HighMoon"),
        new(GAME_FantasyLifeTheGirlWhoStealsTime, 2993780),
        new(GAME_Farlight84, 1928420, "Solarland"),
        new(GAME_Fatekeeper, 2186990, "SLASHER"),
        new(GAME_FateTrigger, 3092530, "S1Game"),
        new(GAME_FinalFantasy7Rebirth, 2909400),
        new(GAME_FinalFantasy7Remake, 1462040, "End"),
        new(GAME_FragPunk, 2943650),
        new(GAME_FridayThe13th, 438740, "SummerCamp"),
        new(GAME_FunkoFusion, 1843310, "FunkoFusion"),
        new(GAME_GearsOfWar4, null, "GearGame", "GearGame.exe"),
        new(GAME_GearsofWarEDay, 3010850, "FairlightConcept"),
        new(GAME_GhostsofTabor, 1957780, "GhostsOfTabor"),
        new(GAME_GhostwireTokyo, 1475810, "Snowfall"),
        new(GAME_Gollum, 1265780),
        new(GAME_Gothic1Remake, 1297900, "G1R"),
        new(GAME_GrayZoneWarfare, 2479810, "GZW"),
        new(GAME_Grounded, 962130, "Maine"),
        new(GAME_Grounded2, 2661300, "Augusta"),
        new(GAME_GTATheTrilogyDefinitiveEdition, 1546970),
        new(GAME_GTATheTrilogyDefinitiveEdition, 1546990),
        new(GAME_GTATheTrilogyDefinitiveEdition, 1547000, "Gameface"),
        new(GAME_HellLetLoose, 686810, "HLL"),
        new(GAME_Highguard, 4128260, "Highguard"),
        new(GAME_HighOnLife2, 2069250, "HighOnLife2"),
        new(GAME_HogwartsLegacy, 990080, "Phoenix"),
        new(GAME_HYENAS, 1989910, "keaton"),
        new(GAME_InfinityNikki, 3164330, "X6Game"),
        new(GAME_IntotheRadius2, 2307350, "IntoTheRadius2"),
        new(GAME_InZOI, 2456740, "BlueClient"),
        new(GAME_KartRiderDrift, 1184140, "KartDrift"),
        new(GAME_KenaBridgeofSpirits, 1954200, "Kena"),
        new(GAME_KingdomHearts3, 2552450, "KINGDOM HEARTS III"),
        new(GAME_Lego2KDrive, 1451810, "LEGO2KDrive"),
        new(GAME_LEGOBatmanLegacyoftheDarkKnight, 2215200, "LEGOBatmanLotDK"),
        new(GAME_LetItDie, 794600, "BrgGame"),
        new(GAME_LiesofP, 1627720, "LiesofP"),
        new(GAME_LifeIsStrange, 319630, "LifeIsStrangeGame"),
        new(GAME_LittleNightmares3, 1392860, "SMG031MP"),
        new(GAME_LordsoftheFallen, 265300),
        new(GAME_LostRecordsBloomAndRage, 1902960, "UNI"),
        new(GAME_LostSoulAside, 3378960),
        new(GAME_MafiaTheOldCountry, 1941540, "MafiaTheOldCountry"),
        new(GAME_MarchofGiants, 1924600),
        new(GAME_MarvelRivals, 2767030, "Marvel"),
        new(GAME_MARVELTokonFightingSouls, 3787240, "MTFS"),
        new(GAME_MeetYourMaker, 1194810, "Sanctuary"),
        new(GAME_MetalGearSolidDelta, 2417610),
        new(GAME_MetroAwakening, 2669410, "Impact"),
        new(GAME_MidnightSuns, 368260, "MidnightSuns"),
        new(GAME_MindsEye, 3265250, "MindsEye"),
        new(GAME_MisaOnline, 4633090),
        new(GAME_MortalKombat1, 1971870, "MK12"),
        new(GAME_MortalRoyale, 922630, "MortalGame"),
        new(GAME_MotoGP24, 2581700, "MotoGP24"),
        new(GAME_NarutotoBorutoShinobiStriker, 633230, "NARUTO"),
        new(GAME_NevernessToEverness, 4508340),
        new(GAME_NewGundamBreaker, 738530, "NewGundamBreaker"),
        new(GAME_OctopathTraveler0, 3014320, "Octopath_Traveler0"),
        new(GAME_OuterWorlds2, 1449110, "Arkansas"),
        new(GAME_OutlastTrials, 1304930, "OPP"),
        new(GAME_Paladins, 444090, "ChaosGame"),
        new(GAME_Palworld, 1623730, "Pal"),
        new(GAME_Paragon, null, "OrionGame"),
        new(GAME_PaxDei, 1995520, "PaxDei"),
        new(GAME_PhantomBladeZero, 4115450, "ProjectPBZ"),
        new(GAME_PlayerUnknownsBattlegrounds, 578080, "TslGame"),
        new(GAME_PromiseMascotAgency, 2585830, "MM"),
        new(GAME_Psychonauts2, 607080, "Psychonauts2"),
        new(GAME_PUBGBlackBudget, 4077740),
        new(GAME_PUBGLite, null, "ShadowTrackerExtra", "PUBGLite-Win64-Shipping.exe"),
        new(GAME_Reanimal, 2129530, "Everholm"),
        new(GAME_Rennsport, 2077750, "Rennsport"),
        new(GAME_RocketLeague, 252950, "TAGame"),
        new(GAME_RogueCompany, 872200, "RogueCompany"),
        new(GAME_ScourgeOutbreak, 227560, "ScourgeGame"),
        new(GAME_SeaOfThieves, 1172620, "Athena"),
        new(GAME_SilentHill2Remake, 2124490, "SHProto"),
        new(GAME_SilverPalace, null, "SilverPalace"),
        new(GAME_Snowbreak, 2668080),
        new(GAME_Solasta2, 2975950, "Brimstone"),
        new(GAME_Spectre, 2641470, "Spectre"),
        new(GAME_SplitFiction, 2001120, "Split"),
        new(GAME_Splitgate, 677620, "PortalWars"),
        new(GAME_Splitgate2, 2918300, "PortalWars2"),
        new(GAME_Squad, 393380, "SquadGame"),
        new(GAME_Stalker2, 1643320, "Stalker2"),
        new(GAME_StarWarsGalacticRacer, 4078430, "StarWarsGalacticRacer"),
        new(GAME_StarWarsHunters, 2842320),
        new(GAME_StarWarsJediFallenOrder, 1172380, "SwGame", "SwGame-Win64-Shipping.exe"),
        new(GAME_StarWarsJediFallenOrder, null, "SwGame", "starwarsjedifallenorder.exe"),
        new(GAME_StarWarsJediFallenOrder, null, "SwGame", "SwGame.exe"),
        new(GAME_StarWarsJediSurvivor, 1774580, "SwGame", "JediSurvivor.exe"),
        new(GAME_StateOfDecay2, 495420, "StateOfDecay2"),
        new(GAME_StellarBlade, 3489700, "SB"),
        new(GAME_Stray, 1332010, "Hk_project"),
        new(GAME_Strinova, 1282270, "PM"),
        new(Game_StyxShardsofDarkness, 355790, "Styx2"),
        new(GAME_Subnautica2, 1962700, "Subnautica2"),
        new(GAME_SuddenAttack2, null, "SA2Game"),
        new(GAME_SuicideSquad, 315210),
        new(GAME_SYNCED, 1008080, "ArkGame"),
        new(GAME_TamasShadowveil, 4354610),
        new(GAME_TEKKEN7, 389730, "TekkenGame"),
        new(GAME_TempestRising, 1486920, "Tempest"),
        new(GAME_TerminullBrigade, 3104410, "Rouge"),
        new(GAME_TheBloodofDawnwalker, 3751260, "Dawnwalker"),
        new(GAME_TheCastingofFrankStone, 2223840, "SMG037UE5"),
        new(GAME_TheDivisionResurgence, 3749720, "TheDivision"),
        new(GAME_TheFinals, 2073850, "Discovery"),
        new(GAME_TheFirstBerserkerKhazan, 2680010, "BBQ"),
        new(GAME_TheFirstDescendant, 2074920, "M1"),
        new(GAME_TheMatrixAwakens, null, "CitySample", "CitySample.exe"),
        new(GAME_ThePathless, 1492680, "Pathless"),
        new(GAME_TheQuarry, 1577120, "SMG026"),
        new(GAME_TheVanishingofEthanCarter, 400430, "EthanCarter"),
        new(GAME_TheVanishingofEthanCarter, 457880, "EthanCarterVR"),
        new(GAME_ThroneAndLiberty, 2429640, "TL"),
        new(GAME_TitanQuest2, 1154030, "TQ2"),
        new(GAME_TonyHawkProSkater12, 2395210, "Base", "THPS12.exe"),
        new(GAME_TonyHawkProSkater34, 2545710, "Base", "THPS34.exe"),
        new(GAME_TorchlightInfinite, 1974050, "UE_game", "torchlight_infinite.exe"),
        new(GAME_TowerOfFantasy, 2064650, "Hotta"),
        new(GAME_TrainSimWorld2020, 530070, "TS2Prototype"),
        new(GAME_UnchartedWatersOrigin, 1574360, "Uwo"),
        new(GAME_Undawn, 1881700, "Toaa"),
        new(GAME_Valorant, null, "ShooterGame", "VALORANT-Win64-Shipping.exe"),
        new(GAME_VEIN, 1857950, "Vein"),
        new(GAME_VisionsofMana, 2490990, "VisionsofMana"),
        new(GAME_WeHappyFew, 320240, "GlimpseGame"),
        new(GAME_WhatRemainsofEdithFinch, 501300, "FinchGame"),
        new(GAME_WildAssault, 2827230, "IronDesert"),
        new(GAME_Wildgate, 3504780, "Nebula"),
        new(GAME_WorldofJadeDynasty, null, "ZhuxianClient"),
        new(GAME_WutheringWaves, 3513350),
    ];

#if DEBUG
    private static readonly EGame[] _ignoredVersions =
    [
        GAME_DeadByDaylight_Old, // Old version of GAME_DeadByDaylight
        GAME_TheFinalsTencent, // Chinese version of GAME_TheFinals
        GAME_Valorant_PRE_11_2, // Old version of GAME_Valorant
        GAME_QQ, // Chinese version of GAME_DreamStar
        GAME_ConanExiles, // Old version of GAME_ConanExilesEnhanced

        // Unknown and need to be checked, but I don't want them logged:
        GAME_TransformersOnline
    ];

    public static void LogMissingPresets()
    {
        var missing = Enum.GetValues<EGame>()
            .Except(_ignoredVersions)
            .Except(_presets.Select(preset => preset.Version))
            .Except(_androidPresets.Select(preset => preset.Version))
            .Select(game => game.ToString())
            .Where(name => !DebugPresetRegex().IsMatch(name))
            .Order()
            .ToArray();

        if (missing.Length > 0)
        {
            Log.Warning("Missing presets ({Count}): {Presets:l} Follow the instructions in GameDiscoveryService.Presets.cs to add them.", missing.Length, string.Join(", ", missing));
        }
    }

    [GeneratedRegex(@"^GAME_(UE\d+_|Placeholder)")]
    private static partial Regex DebugPresetRegex();
#endif
}
