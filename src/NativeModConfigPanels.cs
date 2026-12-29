using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.EventSystems;
using UnityEngine.UI;

// Paineis uGUI 100% nativos de configuracao por Mod (estilo Forge Mod Menu -> Config)
// para Skins, Parceiras IA & Solo, e Coop / DualSense.
internal static class NativeModConfigPanels
{
    static readonly string[] FallbackHeroes = { "Ruby", "Weiss", "Blake", "Yang" };
    static readonly float[] SoloSpeedSteps = { 0.5f, 0.75f, 1.0f, 1.25f, 1.5f, 1.75f, 2.0f };

    static int s_selectedSwitchHeroIdx;
    static readonly int[] s_botSlotHeroIdx = { 1, 2, 3 };
    static int s_openCount;
    static GameObject s_openWitness;

    public static bool IsPanelOpen
    {
        get
        {
            if (s_openCount <= 0) return false;
            if (s_openWitness == null || !s_openWitness.activeInHierarchy)
            {
                s_openCount = 0;
                s_openWitness = null;
                return false;
            }
            return true;
        }
    }

    internal static void NotifyPanelOpened(GameObject witness) { s_openCount++; s_openWitness = witness; }
    internal static void NotifyPanelClosed()
    {
        if (s_openCount > 0) s_openCount--;
        if (s_openCount == 0) s_openWitness = null;
    }

    // Consulta unica usada pelo Luz para bloquear atalhos enquanto um painel nativo esta aberto.
    // Nunca lanca; na duvida retorna false (fail-open).
    internal static bool IsAnyNativeUiOpen()
    {
        try
        {
            return IsPanelOpen || NativeGraphicsMenu.IsPanelOpen || FarewellLoaderBridge.IsNativeUiOpen();
        }
        catch { return false; }
    }

    public static void RegisterAll()
    {
        int ok = 0;
        if (FarewellLoaderBridge.TryRegisterModConfigPanel("farewell.graphics", NativeGraphicsMenu.CreatePanel)) ok++;
        if (FarewellLoaderBridge.TryRegisterModConfigPanel("farewell.skins", CreateSkinsPanel)) ok++;
        if (FarewellLoaderBridge.TryRegisterModConfigPanel("farewell.solo", CreateSoloPanel)) ok++;
        if (FarewellLoaderBridge.TryRegisterModConfigPanel("farewell.coop", CreateCoopPanel)) ok++;

        if (FarewellLoaderBridge.IsLoaderAvailable())
        {
            string msg = "[Farewell] Paineis de configuracao registrados: " + ok + "/4";
            if (ok < 4) Debug.LogWarning(msg);
            else Debug.Log(msg);
        }
    }

    static PanelController CreateSkinsPanel(UnityAction onBack)
    {
        UIManager ui = UIManager.Instance;
        GenericSelectionPanel panel = ui.CreatePanel<GenericSelectionPanel>(ui.PanelPrefabs.GenericSelectionPanel);
        return new NativeModOptionListController(panel, onBack, "CONFIGURAÇÃO DE MOD", "SKINS & PROVADOR", BuildSkinsRows);
    }

    static PanelController CreateSoloPanel(UnityAction onBack)
    {
        UIManager ui = UIManager.Instance;
        GenericSelectionPanel panel = ui.CreatePanel<GenericSelectionPanel>(ui.PanelPrefabs.GenericSelectionPanel);
        return new NativeModOptionListController(panel, onBack, "CONFIGURAÇÃO DE MOD", "PARCEIRAS IA & SOLO", BuildSoloRows);
    }

    static PanelController CreateCoopPanel(UnityAction onBack)
    {
        UIManager ui = UIManager.Instance;
        GenericSelectionPanel panel = ui.CreatePanel<GenericSelectionPanel>(ui.PanelPrefabs.GenericSelectionPanel);
        return new NativeModOptionListController(panel, onBack, "CONFIGURAÇÃO DE MOD", "COOP & DUALSENSE", BuildCoopRows);
    }

    static int GetAvailableHeroCount(FarewellExtras extras)
    {
        List<string> list = extras != null ? extras.GetLicensedCharacterNames() : null;
        return (list != null && list.Count > 0) ? list.Count : FallbackHeroes.Length;
    }

    static string GetAvailableHeroName(FarewellExtras extras, int idx)
    {
        List<string> list = extras != null ? extras.GetLicensedCharacterNames() : null;
        if (list != null && list.Count > 0)
        {
            int c = ((idx % list.Count) + list.Count) % list.Count;
            return list[c];
        }
        int f = ((idx % FallbackHeroes.Length) + FallbackHeroes.Length) % FallbackHeroes.Length;
        return FallbackHeroes[f];
    }

    static int FindClosestSpeedIndex(float val)
    {
        int best = 2; // 1.0x
        float bestDiff = float.MaxValue;
        for (int i = 0; i < SoloSpeedSteps.Length; i++)
        {
            float d = Mathf.Abs(SoloSpeedSteps[i] - val);
            if (d < bestDiff) { bestDiff = d; best = i; }
        }
        return best;
    }

    static void BuildSkinsRows(List<NativeModOptionListController.OptRow> rows)
    {
        Farewell fw = Farewell.ActiveInstance;
        if (fw == null) return;
        LuzConfig cfg = fw.Config;
        SkinManager skins = fw.Skins;

        rows.Add(new NativeModOptionListController.OptRow
        {
            Label = "Usar Skins Customizadas",
            Description = "Ativa ou restaura o visual original da personagem.",
            StatusTag = "SKINS",
            HasCheckbox = true,
            GetChecked = delegate { return cfg.SkinEnabled; },
            OnActivate = delegate
            {
                cfg.SkinEnabled = !cfg.SkinEnabled;
                if (skins != null)
                {
                    if (!cfg.SkinEnabled) skins.Restore();
                    else skins.ForceReload();
                }
            }
        });

        rows.Add(new NativeModOptionListController.OptRow
        {
            Description = "Alterna entre todas as skins instaladas em Farewell/Skins/.",
            GetLabel = delegate { return "Skin Selecionada:  < " + GetActiveSkinDisplayName(fw) + " >"; },
            GetStatusTag = delegate
            {
                List<SkinCatalogEntry> cat = skins != null ? skins.GetFilteredCatalog("All", fw.LocalPlayer) : null;
                return cat != null ? (cat.Count + " SKINS NO ACERVO") : "ACERVO";
            },
            OnActivate = delegate { StepSkinLive(fw, 1); },
            OnStep = delegate(int dir) { StepSkinLive(fw, dir); }
        });

        rows.Add(new NativeModOptionListController.OptRow
        {
            Label = "Lembrar Skin por Personagem",
            Description = "Salva uma skin diferente para Ruby, Weiss, Blake, Yang e time JNPR.",
            StatusTag = "PERFIL",
            HasCheckbox = true,
            GetChecked = delegate { return cfg.SkinPerCharacter; },
            OnActivate = delegate
            {
                cfg.SkinPerCharacter = !cfg.SkinPerCharacter;
                if (skins != null)
                {
                    skins.UsePerCharacterSelection = cfg.SkinPerCharacter;
                    skins.ForceReload();
                }
            }
        });

        rows.Add(new NativeModOptionListController.OptRow
        {
            Label = "Ocultar Arma Original do Jogo",
            Description = "Esconde a arma padrao para usar armas incluidas na skin ou no Armeiro.",
            StatusTag = "ARMAS",
            HasCheckbox = true,
            GetChecked = delegate { return cfg.SkinHideWeapon; },
            OnActivate = delegate
            {
                cfg.SkinHideWeapon = !cfg.SkinHideWeapon;
                if (skins != null) skins.HideOriginalWeapon = cfg.SkinHideWeapon;
            }
        });

        rows.Add(new NativeModOptionListController.OptRow
        {
            Label = "Fitas de Aura na Esquiva",
            Description = "Deixa rastro luminoso ao esquivar (Dodge Trail).",
            StatusTag = "MOVIMENTO",
            HasCheckbox = true,
            GetChecked = delegate { return cfg.DodgeTrailEnabled; },
            OnActivate = delegate { cfg.DodgeTrailEnabled = !cfg.DodgeTrailEnabled; }
        });

        rows.Add(new NativeModOptionListController.OptRow
        {
            Label = "Sorteio de Skin por Partida",
            Description = "Escolhe automaticamente uma skin compativel ao iniciar a fase.",
            StatusTag = "SORTEIO",
            HasCheckbox = true,
            GetChecked = delegate { return cfg.SkinRandomPerMatch; },
            OnActivate = delegate { cfg.SkinRandomPerMatch = !cfg.SkinRandomPerMatch; }
        });

        rows.Add(new NativeModOptionListController.OptRow
        {
            Label = "Atalho Insert em Partida",
            Description = "Permite abrir o painel rapido flutuante (Insert) para Provador 360 e Modo Foto.",
            GetStatusTag = delegate { return "ATALHO: " + cfg.MenuToggleKey; },
            HasCheckbox = true,
            GetChecked = delegate { return cfg.AllowInsertShortcut; },
            OnActivate = delegate { cfg.AllowInsertShortcut = !cfg.AllowInsertShortcut; }
        });
    }

    static string GetActiveSkinDisplayName(Farewell fw)
    {
        if (fw == null || fw.Skins == null) return "Original";
        LuzConfig cfg = fw.Config;
        SkinManager skins = fw.Skins;
        List<SkinCatalogEntry> catalog = skins.GetFilteredCatalog("All", fw.LocalPlayer);
        string currentChar = skins.CurrentCharacterKey;
        string selectedId = (cfg.SkinPerCharacter && !string.IsNullOrEmpty(currentChar))
            ? skins.GetSkinForCharacter(currentChar)
            : cfg.ActiveSkin;
        if (!cfg.SkinEnabled || string.IsNullOrEmpty(selectedId) || catalog == null) return "Original";
        for (int i = 0; i < catalog.Count; i++)
        {
            if (string.Equals(catalog[i].Id, selectedId, StringComparison.OrdinalIgnoreCase))
                return catalog[i].DisplayName;
        }
        return selectedId;
    }

    static void StepSkinLive(Farewell fw, int dir)
    {
        if (fw == null || fw.Skins == null) return;
        LuzConfig cfg = fw.Config;
        SkinManager skins = fw.Skins;
        List<SkinCatalogEntry> catalog = skins.GetFilteredCatalog("All", fw.LocalPlayer);
        if (catalog == null || catalog.Count == 0) return;

        string currentChar = skins.CurrentCharacterKey;
        string selectedId = (cfg.SkinPerCharacter && !string.IsNullOrEmpty(currentChar))
            ? skins.GetSkinForCharacter(currentChar)
            : cfg.ActiveSkin;

        int curIdx = -1;
        if (cfg.SkinEnabled && !string.IsNullOrEmpty(selectedId))
        {
            for (int i = 0; i < catalog.Count; i++)
            {
                if (string.Equals(catalog[i].Id, selectedId, StringComparison.OrdinalIgnoreCase))
                {
                    curIdx = i;
                    break;
                }
            }
        }

        int totalChoices = catalog.Count + 1; // 0 = Original, 1..N = catalog
        int linear = (curIdx + 1 + totalChoices + dir) % totalChoices;

        if (linear == 0)
        {
            if (cfg.SkinPerCharacter && !string.IsNullOrEmpty(currentChar))
            {
                skins.SetSkinForCharacter(currentChar, "");
                cfg.SkinBindings = skins.SavePerCharacterBindings();
            }
            else
            {
                cfg.SkinEnabled = false;
                cfg.ActiveSkin = "";
            }
            skins.Restore();
        }
        else
        {
            SkinCatalogEntry entry = catalog[linear - 1];
            cfg.SkinEnabled = true;
            if (cfg.SkinPerCharacter && !string.IsNullOrEmpty(currentChar))
            {
                skins.SetSkinForCharacter(currentChar, entry.Id);
                cfg.SkinBindings = skins.SavePerCharacterBindings();
            }
            else
            {
                cfg.ActiveSkin = entry.Id;
            }
            skins.ForceReload();
        }
    }

    static void BuildSoloRows(List<NativeModOptionListController.OptRow> rows)
    {
        Farewell fw = Farewell.ActiveInstance;
        if (fw == null) return;
        LuzConfig cfg = fw.Config;
        FarewellExtras extras = fw.Extras;

        Func<string> soloStatus = delegate
        {
            return (GameBridge.IsSoloMatchFast() && fw.LocalPlayer != null)
                ? "PARTIDA SOLO ATIVA"
                : "ENTRE EM PARTIDA SOLO";
        };

        rows.Add(new NativeModOptionListController.OptRow
        {
            Label = "Pause Real no Singleplayer (ESC)",
            Description = "Congela o tempo da partida solo automaticamente ao abrir o menu ESC.",
            StatusTag = "SOLO",
            HasCheckbox = true,
            GetChecked = delegate { return cfg.AutoRealPauseSolo; },
            OnActivate = delegate { cfg.AutoRealPauseSolo = !cfg.AutoRealPauseSolo; }
        });

        rows.Add(new NativeModOptionListController.OptRow
        {
            Label = "Números de Dano Flutuantes",
            Description = "Exibe o dano causado nos Grimm em tempo real.",
            StatusTag = "COMBATE",
            HasCheckbox = true,
            GetChecked = delegate { return cfg.ShowFloatingDamage; },
            OnActivate = delegate { cfg.ShowFloatingDamage = !cfg.ShowFloatingDamage; }
        });

        rows.Add(new NativeModOptionListController.OptRow
        {
            Label = "Mostrar HP Atual / Máximo dos Grimm",
            Description = "Mostra os pontos de vida numericos sobre os inimigos proximos.",
            StatusTag = "COMBATE",
            HasCheckbox = true,
            GetChecked = delegate { return cfg.ShowGrimmHpNumbers; },
            OnActivate = delegate { cfg.ShowGrimmHpNumbers = !cfg.ShowGrimmHpNumbers; }
        });

        rows.Add(new NativeModOptionListController.OptRow
        {
            Label = "Modo Imortal (Solo)",
            Description = "Mantem Aura e Vida sempre cheias em partidas solo.",
            GetStatusTag = soloStatus,
            HasCheckbox = true,
            GetChecked = delegate { return cfg.SoloGodMode; },
            OnActivate = delegate { cfg.SoloGodMode = !cfg.SoloGodMode; }
        });

        rows.Add(new NativeModOptionListController.OptRow
        {
            Label = "Especial Infinito (Solo)",
            Description = "Recarrega a barra de Especial instantaneamente em partidas solo.",
            GetStatusTag = soloStatus,
            HasCheckbox = true,
            GetChecked = delegate { return cfg.SoloInfiniteSpecial; },
            OnActivate = delegate { cfg.SoloInfiniteSpecial = !cfg.SoloInfiniteSpecial; }
        });

        rows.Add(new NativeModOptionListController.OptRow
        {
            Label = "Gravidade Baixa (Solo)",
            Description = "Reduz a gravidade da personagem em partidas solo para combos aereos prolongados.",
            GetStatusTag = soloStatus,
            HasCheckbox = true,
            GetChecked = delegate { return cfg.SoloLowGravity; },
            OnActivate = delegate { cfg.SoloLowGravity = !cfg.SoloLowGravity; }
        });

        rows.Add(new NativeModOptionListController.OptRow
        {
            Label = "Pulo no Ar (Solo)",
            Description = "Permite impulsionar-se novamente no ar com Espaco durante partidas solo.",
            GetStatusTag = soloStatus,
            HasCheckbox = true,
            GetChecked = delegate { return cfg.SoloAirJump; },
            OnActivate = delegate { cfg.SoloAirJump = !cfg.SoloAirJump; }
        });

        rows.Add(new NativeModOptionListController.OptRow
        {
            Description = "Ajusta a velocidade do tempo em partidas solo (0.5x camera lenta ate 2.0x turbo).",
            GetStatusTag = soloStatus,
            GetLabel = delegate
            {
                int idx = FindClosestSpeedIndex(cfg.SoloGameSpeed);
                return "Velocidade do Jogo (Solo):  < " + SoloSpeedSteps[idx].ToString("0.0#", CultureInfo.InvariantCulture) + "x >";
            },
            OnActivate = delegate
            {
                int next = (FindClosestSpeedIndex(cfg.SoloGameSpeed) + 1) % SoloSpeedSteps.Length;
                cfg.SoloGameSpeed = SoloSpeedSteps[next];
            },
            OnStep = delegate(int dir)
            {
                int next = (FindClosestSpeedIndex(cfg.SoloGameSpeed) + SoloSpeedSteps.Length + dir) % SoloSpeedSteps.Length;
                cfg.SoloGameSpeed = SoloSpeedSteps[next];
            }
        });

        if (extras != null)
        {
            rows.Add(new NativeModOptionListController.OptRow
            {
                Description = "Use ◄ A / D ► para escolher a personagem licenciada e Clique/Enter para trocar no meio da partida solo.",
                GetStatusTag = soloStatus,
                GetLabel = delegate
                {
                    return "Trocar Personagem Mid-Game:  < " + GetAvailableHeroName(extras, s_selectedSwitchHeroIdx) + " >";
                },
                OnStep = delegate(int dir)
                {
                    int cnt = GetAvailableHeroCount(extras);
                    s_selectedSwitchHeroIdx = (s_selectedSwitchHeroIdx + cnt + dir) % cnt;
                },
                OnActivate = delegate
                {
                    if (!GameBridge.IsSoloMatchFast() || fw.LocalPlayer == null)
                    {
                        fw.NotifyPublic("Entre em uma partida solo primeiro.");
                        return;
                    }
                    int cnt = GetAvailableHeroCount(extras);
                    int clamped = ((s_selectedSwitchHeroIdx % cnt) + cnt) % cnt;
                    string msg;
                    extras.SwitchCharacterMidGameSolo(clamped, out msg);
                    fw.NotifyPublic(msg);
                }
            });

            for (int s = 0; s < FarewellExtras.MaxBotPartners; s++)
            {
                int capturedSlot = s;
                rows.Add(new NativeModOptionListController.OptRow
                {
                    Description = "Use ◄ A / D ► para escolher a heroina e Clique/Enter para invocar ou substituir a Parceira IA no Slot " + (capturedSlot + 1) + ".",
                    GetStatusTag = delegate { return "ESQUADRÃO IA: " + extras.ActiveBotCount + "/3"; },
                    GetLabel = delegate
                    {
                        string pick = GetAvailableHeroName(extras, s_botSlotHeroIdx[capturedSlot]);
                        string active = extras.GetBotSlotName(capturedSlot);
                        if (!string.IsNullOrEmpty(active))
                            return "Parceira IA Slot " + (capturedSlot + 1) + " [" + active + "]:  < " + pick + " >";
                        return "Parceira IA Slot " + (capturedSlot + 1) + ":  < " + pick + " >";
                    },
                    OnStep = delegate(int dir)
                    {
                        int cnt = GetAvailableHeroCount(extras);
                        s_botSlotHeroIdx[capturedSlot] = (s_botSlotHeroIdx[capturedSlot] + cnt + dir) % cnt;
                    },
                    OnActivate = delegate
                    {
                        PlayerCharacter curLocal = fw.LocalPlayer;
                        if (!GameBridge.IsSoloMatchFast() || curLocal == null)
                        {
                            fw.NotifyPublic("Entre em uma partida solo primeiro.");
                            return;
                        }
                        int cnt = GetAvailableHeroCount(extras);
                        int clamped = ((s_botSlotHeroIdx[capturedSlot] % cnt) + cnt) % cnt;
                        string msg;
                        extras.SpawnOrReplaceBotInSlotSolo(capturedSlot, clamped, curLocal, out msg);
                        fw.NotifyPublic(msg);
                    }
                });
            }

            rows.Add(new NativeModOptionListController.OptRow
            {
                Description = "Invoca 3 aliadas controladas por IA leve para lutar ao seu lado no Solo.",
                GetStatusTag = delegate { return "ESQUADRÃO IA: " + extras.ActiveBotCount + "/3"; },
                GetLabel = delegate
                {
                    bool inSolo = GameBridge.IsSoloMatchFast() && fw.LocalPlayer != null;
                    return inSolo
                        ? ("Invocar Equipe Completa (3 IAs) — Ativas: " + extras.ActiveBotCount + "/3")
                        : "Invocar Equipe Completa (3 IAs) [Apenas em Solo]";
                },
                OnActivate = delegate
                {
                    PlayerCharacter curLocal = fw.LocalPlayer;
                    if (!GameBridge.IsSoloMatchFast() || curLocal == null)
                    {
                        fw.NotifyPublic("Entre em uma partida solo primeiro.");
                        return;
                    }
                    string m;
                    extras.SpawnFullTeamSquadSolo(curLocal, out m);
                    fw.NotifyPublic(m);
                }
            });

            rows.Add(new NativeModOptionListController.OptRow
            {
                Label = "Remover Todas as Parceiras IA",
                Description = "Dispensa imediatamente todas as parceiras IA invocadas na fase.",
                GetStatusTag = delegate { return "ESQUADRÃO IA: " + extras.ActiveBotCount + "/3"; },
                OnActivate = delegate
                {
                    extras.ClearAllBotPartners();
                    fw.NotifyPublic("Parceiras IA removidas.");
                }
            });
        }
    }

    static void BuildCoopRows(List<NativeModOptionListController.OptRow> rows)
    {
        Farewell fw = Farewell.ActiveInstance;
        if (fw == null) return;
        LuzConfig cfg = fw.Config;

        rows.Add(new NativeModOptionListController.OptRow
        {
            Label = "HUD da Dupla & Squad Online (F11)",
            Description = "Ativa compartilhamento de status, seta direcional e sincronizacao de skins.",
            StatusTag = "COOP",
            HasCheckbox = true,
            GetChecked = delegate { return cfg.DuoOnline; },
            OnActivate = delegate
            {
                fw.ToggleDuoOnlineFromNative();
            }
        });

        rows.Add(new NativeModOptionListController.OptRow
        {
            Label = "Sincronizar Skin no Coop",
            Description = "Envia e exibe skins customizadas entre jogadores que usam Farewell.",
            StatusTag = "COOP",
            HasCheckbox = true,
            GetChecked = delegate { return cfg.DuoShareSkin; },
            OnActivate = delegate
            {
                cfg.DuoShareSkin = !cfg.DuoShareSkin;
                fw.SkinSyncMgr.SetSharing(cfg.DuoOnline && cfg.DuoShareSkin);
            }
        });

        rows.Add(new NativeModOptionListController.OptRow
        {
            Label = "Seta de Direção do Parceiro (F1)",
            Description = "Mostra na borda da tela para onde o parceiro foi quando fora de visao.",
            StatusTag = "HUD",
            HasCheckbox = true,
            GetChecked = delegate { return cfg.DuoDirection; },
            OnActivate = delegate { cfg.DuoDirection = fw.DuoMgr.direction = !cfg.DuoDirection; }
        });

        rows.Add(new NativeModOptionListController.OptRow
        {
            Label = "Ícones PlayStation 5 (F5)",
            Description = "Substitui icones de controle da interface pelos simbolos do DualSense PS5.",
            StatusTag = "CONTROLE",
            HasCheckbox = true,
            GetChecked = delegate { return cfg.Ps5Icons; },
            OnActivate = delegate
            {
                cfg.Ps5Icons = !cfg.Ps5Icons;
                if (!cfg.Ps5Icons) fw.IconsMgr.Restore();
                else fw.IconsMgr.Scan();
            }
        });

        rows.Add(new NativeModOptionListController.OptRow
        {
            Label = "DualSense: Gatilhos Adaptativos (L2/R2)",
            Description = "Aplica resistencia nos gatilhos do controle PS5 durante ataques e aura baixa.",
            StatusTag = "DUALSENSE",
            HasCheckbox = true,
            GetChecked = delegate { return cfg.DualSenseTriggers; },
            OnActivate = delegate { cfg.DualSenseTriggers = !cfg.DualSenseTriggers; }
        });

        rows.Add(new NativeModOptionListController.OptRow
        {
            Label = "DualSense: Barra de LED por Heroína",
            Description = "Ilumina a barra de LED do controle com a cor de Ruby, Weiss, Blake ou Yang.",
            StatusTag = "DUALSENSE",
            HasCheckbox = true,
            GetChecked = delegate { return cfg.DualSenseLed; },
            OnActivate = delegate { cfg.DualSenseLed = !cfg.DualSenseLed; }
        });

        rows.Add(new NativeModOptionListController.OptRow
        {
            Label = "DualSense: Silenciar Pulsos de Ping",
            Description = "Desativa a vibracao do controle quando um aliado marca um ponto no mapa.",
            StatusTag = "PING",
            HasCheckbox = true,
            GetChecked = delegate { return cfg.PingMuted; },
            OnActivate = delegate { cfg.PingMuted = !cfg.PingMuted; }
        });
    }
}

internal sealed class NativeModOptionListController : PanelController
{
    public sealed class OptRow
    {
        public string Label;
        public string Description;
        public string StatusTag;
        public bool HasCheckbox;
        public Func<string> GetLabel;
        public Func<bool> GetChecked;
        public Func<string> GetStatusTag;
        public Action OnActivate;
        public Action<int> OnStep;

        public string ResolveLabel() { return GetLabel != null ? GetLabel() : (Label ?? ""); }
        public bool ResolveChecked() { return GetChecked != null && GetChecked(); }
        public string ResolveStatusTag() { return GetStatusTag != null ? GetStatusTag() : (StatusTag ?? ""); }
    }

    sealed class BoundRow
    {
        public OptRow Row;
        public GenericSelectionItem Item;
    }

    const string ControlHintText = "Clique/Enter: Alternar  •  ◄ A / D ►: Ajustar  •  ESC: Voltar";
    const string ControlHintPagedText = "Clique/Enter: Alternar  •  ◄ A / D ►: Ajustar  •  Q / E: Página  •  ESC: Voltar";

    static readonly FieldInfo s_fiAllocIdx = typeof(GenericSelectionPanel).GetField("m_selectionItemAllocationIndex", BindingFlags.Instance | BindingFlags.NonPublic);

    readonly GenericSelectionPanel m_optPanel;
    readonly UnityAction m_onBack;
    readonly string m_preface;
    readonly string m_title;
    readonly Action<List<OptRow>> m_builder;
    readonly List<OptRow> m_rows = new List<OptRow>(16);
    readonly List<BoundRow> m_visibleRows = new List<BoundRow>(8);
    readonly List<GameObject> m_rowButtons = new List<GameObject>(8);
    GameObject m_pageButtonObj;
    PrestigeDetailsBox m_detailsBox;
    Text m_descText;
    OptRow m_selectedRow;
    int m_page;
    int m_totalPages = 1;
    float m_nextAxisRepeat;
    bool m_countedOpen;

    public NativeModOptionListController(GenericSelectionPanel panel, UnityAction onBack, string preface, string title, Action<List<OptRow>> builder)
        : base(panel)
    {
        m_optPanel = panel;
        m_onBack = onBack;
        m_preface = preface;
        m_title = title;
        m_builder = builder;
        try
        {
            UIManager ui = UIManager.Instance;
            if (ui != null && ui.PanelPrefabs != null && ui.PanelPrefabs.PrestigeDetailsBox != null && panel != null)
            {
                m_detailsBox = ui.CreateWidget<PrestigeDetailsBox>(ui.PanelPrefabs.PrestigeDetailsBox, panel.transform);
                if (m_detailsBox != null)
                    NativeGraphicsMenu.StripLocalizeAndDesc(m_detailsBox.gameObject);
            }
        }
        catch { }
    }

    public override void Initialize()
    {
        base.Initialize();
        if (!m_countedOpen)
        {
            m_countedOpen = true;
            NativeModConfigPanels.NotifyPanelOpened(m_optPanel != null ? m_optPanel.gameObject : null);
        }
        if (m_optPanel == null) return;

        if (m_optPanel.TitlePrefaceLocalization != null) m_optPanel.TitlePrefaceLocalization.enabled = false;
        if (m_optPanel.TitleLocalization != null) m_optPanel.TitleLocalization.enabled = false;
        if (m_optPanel.TitlePrefaceLabel != null) m_optPanel.TitlePrefaceLabel.text = m_preface;
        if (m_optPanel.TitleLabel != null) m_optPanel.TitleLabel.text = m_title;

        if (m_optPanel.DescriptionBar != null)
        {
            m_optPanel.DescriptionBar.SetActive(true);
            NativeGraphicsMenu.StripLocalizeAndDesc(m_optPanel.DescriptionBar);
            m_descText = m_optPanel.DescriptionBar.GetComponentInChildren<Text>(true);
            if (m_descText != null) m_descText.gameObject.SetActive(true);
        }

        if (m_optPanel.BackButton != null)
        {
            m_optPanel.BackButton.gameObject.SetActive(true);
            NativeGraphicsMenu.ClearButtonDelegates(m_optPanel.BackButton);
            m_optPanel.BackButton.onClick = new Button.ButtonClickedEvent();
            m_optPanel.BackButton.onClick.AddListener(HandleBack);
        }

        m_rows.Clear();
        if (m_builder != null) m_builder(m_rows);
        m_page = 0;
        Rebuild(0);
    }

    public override void CleanUp()
    {
        Farewell fw = Farewell.ActiveInstance;
        if (fw != null) fw.SaveConfigSafe();
        if (m_countedOpen)
        {
            m_countedOpen = false;
            NativeModConfigPanels.NotifyPanelClosed();
        }
        base.CleanUp();
    }

    void HandleBack()
    {
        Farewell fw = Farewell.ActiveInstance;
        if (fw != null) fw.SaveConfigSafe();
        if (m_onBack != null) m_onBack.Invoke();
    }

    void Rebuild(int focusLocalIdx)
    {
        if (m_optPanel == null || m_optPanel.SelectionItems == null || m_optPanel.SelectionItems.Length == 0)
            return;

        if (s_fiAllocIdx != null) s_fiAllocIdx.SetValue(m_optPanel, 0);
        for (int i = 0; i < m_optPanel.SelectionItems.Length; i++)
        {
            GenericSelectionItem poolItem = m_optPanel.SelectionItems[i];
            if (poolItem != null)
            {
                if (poolItem.Button != null)
                    NativeGraphicsMenu.ClearButtonDelegates(poolItem.Button);
                poolItem.gameObject.SetActive(false);
            }
        }

        Transform bp = m_optPanel.SelectionItems[0].transform.parent;
        if (bp != null)
        {
            VerticalLayoutGroup vlg = bp.GetComponent<VerticalLayoutGroup>();
            if (vlg != null) vlg.spacing = 10f;
        }

        m_visibleRows.Clear();
        m_rowButtons.Clear();
        m_pageButtonObj = null;

        int maxSlots = m_optPanel.SelectionItems.Length;
        bool needsPaging = m_rows.Count > maxSlots || m_rows.Count > 8;
        int pageSize = needsPaging ? Mathf.Max(1, Mathf.Min(7, maxSlots - 1)) : maxSlots;
        m_totalPages = Mathf.Max(1, (m_rows.Count + pageSize - 1) / pageSize);
        m_page = ((m_page % m_totalPages) + m_totalPages) % m_totalPages;

        int start = m_page * pageSize;
        int end = Mathf.Min(m_rows.Count, start + pageSize);

        UpdateControlHintBar();

        GenericSelectionItem firstItem = null;
        GenericSelectionItem focusItem = null;

        for (int i = start; i < end; i++)
        {
            GenericSelectionItem item = m_optPanel.AllocateGenericSelectionItem();
            if (item == null) break;

            NativeGraphicsMenu.StripLocalizeAndDesc(item.gameObject);
            if (item.Localization != null) item.Localization.enabled = false;

            LayoutElement le = item.GetComponent<LayoutElement>();
            if (le == null) le = item.gameObject.AddComponent<LayoutElement>();
            le.preferredHeight = 52f;
            le.minHeight = 52f;

            OptRow row = m_rows[i];
            if (item.Checkbox != null) item.Checkbox.SetActive(row.HasCheckbox);
            if (item.CheckboxCheck != null) item.CheckboxCheck.SetActive(row.ResolveChecked());
            if (item.Label != null) item.Label.text = row.ResolveLabel();

            OptRow capturedRow = row;
            if (item.Button != null)
            {
                NativeGraphicsMenu.ClearButtonDelegates(item.Button);
                item.Button.event_OnButtonSelected += delegate { ShowRowDetails(capturedRow); };
                item.Button.onClick = new Button.ButtonClickedEvent();
                item.Button.onClick.AddListener(delegate
                {
                    if (capturedRow.OnActivate != null) capturedRow.OnActivate();
                    Farewell fw = Farewell.ActiveInstance;
                    if (fw != null) fw.SaveConfigSafe();
                    RefreshVisibleRowsInPlace(capturedRow);
                });
            }

            m_visibleRows.Add(new BoundRow { Row = row, Item = item });
            m_rowButtons.Add(item.Button != null ? item.Button.gameObject : item.gameObject);

            int localIdx = m_visibleRows.Count - 1;
            if (firstItem == null) firstItem = item;
            if (localIdx == focusLocalIdx) focusItem = item;
        }

        if (m_totalPages > 1)
        {
            GenericSelectionItem pageItem = m_optPanel.AllocateGenericSelectionItem();
            if (pageItem != null)
            {
                NativeGraphicsMenu.StripLocalizeAndDesc(pageItem.gameObject);
                if (pageItem.Localization != null) pageItem.Localization.enabled = false;

                LayoutElement le = pageItem.GetComponent<LayoutElement>();
                if (le == null) le = pageItem.gameObject.AddComponent<LayoutElement>();
                le.preferredHeight = 48f;
                le.minHeight = 48f;

                if (pageItem.Checkbox != null) pageItem.Checkbox.SetActive(false);
                if (pageItem.CheckboxCheck != null) pageItem.CheckboxCheck.SetActive(false);
                if (pageItem.Label != null)
                    pageItem.Label.text = "PÁGINA " + (m_page + 1) + "/" + m_totalPages + "  —  PRÓXIMA PÁGINA  ►";

                if (pageItem.Button != null)
                {
                    NativeGraphicsMenu.ClearButtonDelegates(pageItem.Button);
                    pageItem.Button.event_OnButtonSelected += delegate
                    {
                        ShowCustomDetails(
                            "NAVEGAÇÃO DE PÁGINAS (" + (m_page + 1) + "/" + m_totalPages + ")",
                            "Clique, aperte Enter, ou use ◄ A / D ► ou Q / E para alternar entre as páginas de opções.",
                            "PÁGINA " + (m_page + 1) + "/" + m_totalPages);
                    };
                    pageItem.Button.onClick = new Button.ButtonClickedEvent();
                    pageItem.Button.onClick.AddListener(delegate
                    {
                        m_page = (m_page + 1) % m_totalPages;
                        Rebuild(0);
                    });
                    m_pageButtonObj = pageItem.Button.gameObject;
                }
                if (firstItem == null) firstItem = pageItem;
            }
        }

        GenericSelectionItem target = focusItem != null ? focusItem : firstItem;
        if (target != null && target.Button != null)
        {
            m_optPanel.FirstSelected = target.Button;
            ForceSelection(target.Button.gameObject);
            int selLocal = Mathf.Clamp(focusLocalIdx, 0, m_visibleRows.Count - 1);
            if (selLocal >= 0 && selLocal < m_visibleRows.Count)
                ShowRowDetails(m_visibleRows[selLocal].Row);
        }
    }

    void RefreshVisibleRowsInPlace(OptRow activeRow)
    {
        for (int i = 0; i < m_visibleRows.Count; i++)
        {
            BoundRow br = m_visibleRows[i];
            if (br == null || br.Row == null || br.Item == null) continue;
            if (br.Item.CheckboxCheck != null)
                br.Item.CheckboxCheck.SetActive(br.Row.ResolveChecked());
            if (br.Item.Label != null)
                br.Item.Label.text = br.Row.ResolveLabel();
        }
        ShowRowDetails(activeRow != null ? activeRow : m_selectedRow);
    }

    void UpdateControlHintBar()
    {
        if (m_descText == null || m_detailsBox == null) return;
        if (m_optPanel != null && m_optPanel.DescriptionBar != null && !m_optPanel.DescriptionBar.activeSelf)
            m_optPanel.DescriptionBar.SetActive(true);
        if (!m_descText.gameObject.activeSelf)
            m_descText.gameObject.SetActive(true);
        m_descText.text = m_totalPages > 1 ? ControlHintPagedText : ControlHintText;
    }

    void ShowRowDetails(OptRow row)
    {
        if (row == null) return;
        m_selectedRow = row;
        string title = row.ResolveLabel();
        string desc = row.Description ?? "";
        string tag = row.ResolveStatusTag();
        ShowCustomDetails(title, desc, string.IsNullOrEmpty(tag) ? m_title : tag);
    }

    void ShowCustomDetails(string title, string desc, string statusTag)
    {
        if (m_detailsBox != null)
        {
            if (m_detailsBox.DetailsLabel != null)
                m_detailsBox.DetailsLabel.text = (title ?? "") + "\n\n" + (desc ?? "");
            if (m_detailsBox.ProgressLabel != null)
                m_detailsBox.ProgressLabel.text = string.IsNullOrEmpty(statusTag) ? m_title : statusTag;
            UpdateControlHintBar();
        }
        else if (m_descText != null)
        {
            if (m_optPanel != null && m_optPanel.DescriptionBar != null && !m_optPanel.DescriptionBar.activeSelf)
                m_optPanel.DescriptionBar.SetActive(true);
            if (!m_descText.gameObject.activeSelf)
                m_descText.gameObject.SetActive(true);
            m_descText.text = desc ?? "";
        }
    }

    protected override void UpdateController()
    {
        base.UpdateController();
        ApplicationManager app = ApplicationManager.Instance;
        PlayerInput pi = app != null ? app.PlayerInput : null;
        bool closePressed = (pi != null && pi.MenuClose != null && pi.MenuClose.WasPressed) || Input.GetKeyDown(KeyCode.Escape);
        if (closePressed)
        {
            if (pi != null && pi.MenuClose != null) pi.MenuClose.ClearInputState();
            HandleBack();
            return;
        }

        if (m_totalPages > 1)
        {
            if (Input.GetKeyDown(KeyCode.Q))
            {
                m_page = (m_page + m_totalPages - 1) % m_totalPages;
                Rebuild(0);
                return;
            }
            if (Input.GetKeyDown(KeyCode.E))
            {
                m_page = (m_page + 1) % m_totalPages;
                Rebuild(0);
                return;
            }
        }

        int stepDir = 0;
        if (Input.GetKeyDown(KeyCode.LeftArrow) || Input.GetKeyDown(KeyCode.A)) stepDir = -1;
        else if (Input.GetKeyDown(KeyCode.RightArrow) || Input.GetKeyDown(KeyCode.D)) stepDir = 1;
        else if (pi != null && Time.unscaledTime >= m_nextAxisRepeat)
        {
            if (pi.AnalogCameraLeft != null && pi.AnalogCameraLeft.IsPressed) { stepDir = -1; m_nextAxisRepeat = Time.unscaledTime + 0.22f; }
            else if (pi.AnalogCameraRight != null && pi.AnalogCameraRight.IsPressed) { stepDir = 1; m_nextAxisRepeat = Time.unscaledTime + 0.22f; }
        }

        if (stepDir != 0 && EventSystem.current != null && EventSystem.current.currentSelectedGameObject != null)
        {
            GameObject sel = EventSystem.current.currentSelectedGameObject;
            if (m_pageButtonObj != null && sel == m_pageButtonObj && m_totalPages > 1)
            {
                m_page = (m_page + m_totalPages + stepDir) % m_totalPages;
                Rebuild(0);
                return;
            }

            for (int i = 0; i < m_rowButtons.Count; i++)
            {
                if (m_rowButtons[i] == sel && i < m_visibleRows.Count)
                {
                    OptRow row = m_visibleRows[i].Row;
                    if (row != null && row.OnStep != null)
                    {
                        row.OnStep(stepDir);
                        Farewell fw = Farewell.ActiveInstance;
                        if (fw != null) fw.SaveConfigSafe();
                        RefreshVisibleRowsInPlace(row);
                    }
                    break;
                }
            }
        }
    }
}
