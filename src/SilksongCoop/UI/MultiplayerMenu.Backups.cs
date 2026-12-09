using System;
using System.Collections.Generic;
using System.Linq;
using SilksongCoop.Game;
using SilksongCoop.Game.World;
using UnityEngine;
using UnityEngine.UI;

namespace SilksongCoop.UI;

/// <summary>
/// Copias de seguridad de un mundo, desde su fila en «Hostear una partida»: la lista de copias (cada vez que se abrió el
/// mundo, los rescates y las de antes de restaurar), quién hay en cada una y qué lleva cada personaje, y restaurar el
/// mundo entero o solo el personaje de un invitado. Así el anfitrión lo resuelve solo, sin mover archivos ni mandar nada.
/// Las páginas son del menú: títulos y botones centrados, y las listas en una columna centrada y alineada a la izquierda.
/// </summary>
internal sealed partial class MultiplayerMenu {
    private const int BackupsPage = 11;
    private const int BackupDetailPage = 12;
    private const int RestoreConfirmPage = 13;

    /// <summary>Copias por página de la lista (más no caben en la pantalla).</summary>
    private const int BackupsPerPage = 4;

    /// <summary>Personajes por página del detalle de una copia.</summary>
    private const int CharactersPerPage = 3;

    private Text _backupsTitle;
    private GameObject _backupsList;
    private Text _detailTitle;
    private GameObject _detailList;
    private Text _restoreQuestion;
    private Text _restoreDetail;

    private CoopWorldInfo _backupWorld;
    private List<BackupInfo> _backups = new();
    private int _backupsOffset;
    private int _detailOffset;

    /// <summary>Copia abierta en el detalle (null: el mundo tal como está ahora).</summary>
    private BackupInfo _openBackup;

    /// <summary>Lo que se va a restaurar: el personaje de un invitado, o null para el mundo entero.</summary>
    private SavedCharacter _restoreCharacter;

    /// <summary>La confirmación es de «Deshacer la última restauración» (Cancelar vuelve a la lista de copias).</summary>
    private bool _undoing;

    /// <summary>Texto del mundo o personaje que guardó una versión más nueva del mod (no se abre ni se restaura).</summary>
    private static string NewerVersionLabel() =>
        Lang.T("guardado con una versión más nueva del mod", "saved with a newer version of the mod");

    private static string NewerVersionText() => Lang.T(
        "Ese mundo se guardó con una versión más nueva del mod: actualiza el mod para abrirlo.",
        "That world was saved with a newer version of the mod: update the mod to open it.");

    private void BuildBackupPages() {
        var list = NewPage(BackupsPage, menu: true);
        _backupsTitle = AddText(list, string.Empty, HeadingSize, title: true);
        _backupsList = AddList(list, "Backups");

        var detail = NewPage(BackupDetailPage, menu: true);
        _detailTitle = AddText(detail, string.Empty, HeadingSize, title: true);
        _detailList = AddList(detail, "BackupDetail");

        BuildCharacterPages();

        var confirm = NewPage(RestoreConfirmPage, menu: true);
        AddText(confirm, Lang.T("¿Restaurar esta copia?", "Restore this backup?"), HeadingSize, title: true);
        _restoreQuestion = AddParagraph(confirm, InfoSize);
        _restoreDetail = AddParagraph(confirm, InfoSize);
        var buttons = AddMenuRow(confirm, "RestoreButtons", spacing: LeftRowSpacing);
        AddButton(buttons, Lang.T("Cancelar", "Cancel"), () => ShowPage(_undoing ? BackupsPage : BackupDetailPage));
        AddButton(buttons, Lang.T("Restaurar", "Restore"), ConfirmRestore);
    }

    private static string FormatDate(DateTime date) => date.ToString("dd/MM/yyyy HH:mm");

    /// <summary>Desde la fila del mundo: abre su lista de copias.</summary>
    private void OpenBackups(CoopWorldInfo world) {
        if (Busy) {
            return;
        }

        _backupWorld = world;
        _backups = WorldStore.ListBackups(world.Id);
        _backupsOffset = 0;
        _undoing = false;
        RefreshBackups();
        ShowPage(BackupsPage);
    }

    private void RefreshBackups() {
        Clear(_backupsList);
        _backupsTitle.text = Lang.F("Copias de «{0}»", "Backups of \"{0}\"", _backupWorld.Name);

        var controls = AddMenuRow(_backupsList, "BackupsControls", spacing: LeftRowSpacing);
        AddButton(controls, Lang.T("Ver cómo está ahora", "See how it is now"), () => OpenBackupDetail(null));
        AddButton(controls, Lang.T("Personajes", "Characters"), OpenCharacters);
        // La última «antes de restaurar»: volver a como estaba el mundo antes de la última restauración
        var undo = _backups.FirstOrDefault(b => b.Kind == BackupKind.BeforeRestore);
        if (undo != null) {
            AddButton(controls, Lang.T("Deshacer la última restauración", "Undo the last restore"), () => AskUndo(undo));
        }

        if (_backupsOffset > 0) {
            AddButton(controls, Lang.T("Más recientes", "Newer"), () => {
                _backupsOffset = Math.Max(0, _backupsOffset - BackupsPerPage);
                RefreshBackups();
                SelectFirst();
            });
        }

        if (_backupsOffset + BackupsPerPage < _backups.Count) {
            AddButton(controls, Lang.T("Más antiguas", "Older"), () => {
                _backupsOffset += BackupsPerPage;
                RefreshBackups();
                SelectFirst();
            });
        }

        if (_backups.Count == 0) {
            AddText(_backupsList, Lang.T("Aún no hay copias: se hace una la próxima vez que abras este mundo.",
                "No backups yet: one is made the next time you open this world."), InfoSize);
        }

        foreach (var backup in _backups.Skip(_backupsOffset).Take(BackupsPerPage)) {
            var target = backup;
            AddButton(_backupsList, BackupLabel(backup), () => OpenBackupDetail(target));
        }
    }

    private static string BackupLabel(BackupInfo backup) {
        var date = FormatDate(backup.Date);
        var time = CharacterSummary.FormatTime(backup.HostPlayTime);
        var label = backup.Characters == 1
            ? Lang.F("{0}  ·  anfitrión {1}  ·  1 invitado", "{0}  ·  host {1}  ·  1 guest", date, time)
            : Lang.F("{0}  ·  anfitrión {1}  ·  {2} invitados", "{0}  ·  host {1}  ·  {2} guests", date, time, backup.Characters);
        return label + backup.Kind switch {
            BackupKind.Rescue => Lang.T("  ·  rescate", "  ·  rescue"),
            BackupKind.BeforeRestore => Lang.T("  ·  antes de restaurar", "  ·  before restoring"),
            _ => string.Empty
        };
    }

    private void OpenBackupDetail(BackupInfo backup) {
        _openBackup = backup;
        _undoing = false;
        _detailOffset = 0;
        RefreshBackupDetail();
        ShowPage(BackupDetailPage);
    }

    private void RefreshBackupDetail() {
        Clear(_detailList);
        var backup = _openBackup;
        var characters = WorldStore.ReadCharacters(_backupWorld.Id, backup?.Name);
        // Para comparar con lo de ahora (no hace falta si lo abierto ya es lo de ahora)
        var current = backup == null ? null : WorldStore.ReadCharacters(_backupWorld.Id, null);
        _detailTitle.text = backup == null
            ? Lang.F("«{0}» ahora", "\"{0}\" now", _backupWorld.Name)
            : Lang.F("Copia del {0}", "Backup from {0}", FormatDate(backup.Date));
        if (characters.Count == 0) {
            AddText(_detailList, Lang.T("No se pudo leer esta copia.", "This backup could not be read."), InfoSize);
        }

        // Por páginas: en un mundo pueden quedar personajes de muchos amigos y no caben todos en la pantalla
        _detailOffset = Math.Min(_detailOffset, Math.Max(0, characters.Count - 1));
        foreach (var character in characters.Skip(_detailOffset).Take(CharactersPerPage)) {
            // El nombre y, si es un invitado de una copia, su botón de restaurar en la misma fila
            var row = AddMenuRow(_detailList, "Character", spacing: LeftRowSpacing);
            var newer = character.NewerVersion ? "  ·  " + NewerVersionLabel() : string.Empty;
            var label = AddText(row, $"{CharacterName(character)}{Comparison(character, current)}{newer}", InfoSize);
            label.color = new Color(1f, 0.95f, 0.75f, 0.95f);
            if (backup != null && !character.IsHost && !character.NewerVersion) {
                var target = character;
                AddButton(row, Lang.T("Restaurar", "Restore"), () => AskRestore(target));
            }

            AddParagraph(_detailList, InfoSize, natural: true).text = SummaryText(character.Summary);
        }

        var controls = AddMenuRow(_detailList, "DetailControls", spacing: LeftRowSpacing);
        if (_detailOffset > 0) {
            AddButton(controls, Lang.T("Anteriores", "Previous"), () => {
                _detailOffset = Math.Max(0, _detailOffset - CharactersPerPage);
                RefreshBackupDetail();
                SelectFirst();
            });
        }

        if (_detailOffset + CharactersPerPage < characters.Count) {
            AddButton(controls, Lang.T("Siguientes", "Next"), () => {
                _detailOffset += CharactersPerPage;
                RefreshBackupDetail();
                SelectFirst();
            });
        }

        if (backup != null && characters.Count > 0 && !characters.Any(c => c.NewerVersion)) {
            AddButton(controls, Lang.T("Restaurar el mundo entero a esta copia", "Restore the whole world to this backup"),
                () => AskRestore(null));
        }
    }

    /// <summary>Lo que lleva un personaje, en el idioma del juego.</summary>
    private static string SummaryText(CharacterSummary summary) =>
        Lang.F("{0}  ·  {1} máscaras  ·  {2} de seda  ·  aguja +{3}  ·  {4} habilidades  ·  {5} herramientas  ·  {6} rosarios",
            "{0}  ·  {1} masks  ·  {2} silk  ·  needle +{3}  ·  {4} abilities  ·  {5} tools  ·  {6} rosaries",
            CharacterSummary.FormatTime(summary.PlayTime), summary.Masks, summary.SilkMax, summary.NeedleUpgrades,
            summary.Abilities, summary.Tools, summary.Rosaries);

    private static string CharacterName(SavedCharacter character) {
        if (character.IsHost) {
            return Lang.T("Anfitrión", "Host");
        }

        var name = string.IsNullOrEmpty(character.Name)
            ? Lang.F("Invitado sin nombre ({0})", "Unnamed guest ({0})", WorldStore.Short(character.Key))
            : character.Name;
        return Lang.F("{0}  ·  guardado el {1}", "{0}  ·  saved {1}", name, FormatDate(character.LastSaved));
    }

    /// <summary>Si en la copia este personaje tiene más que ahora (o ya no está ahora): para encontrar la buena de un vistazo.</summary>
    private static string Comparison(SavedCharacter character, List<SavedCharacter> current) {
        if (current == null) {
            return string.Empty;
        }

        var now = current.FirstOrDefault(c => c.IsHost == character.IsHost && c.Key == character.Key);
        if (now == null) {
            return Lang.T("  ·  ya no está", "  ·  not there now");
        }

        return CharacterSummary.Losses(character.Summary, now.Summary).Count > 0
            ? Lang.T("  ·  tenía más que ahora", "  ·  had more than now")
            : string.Empty;
    }

    /// <summary>Pide confirmar «Deshacer la última restauración»: el mundo vuelve a la última copia «antes de restaurar».</summary>
    private void AskUndo(BackupInfo undo) {
        _openBackup = undo;
        _restoreCharacter = null;
        _undoing = true;
        _restoreQuestion.text = Lang.F("¿Deshacer la última restauración de «{0}»?", "Undo the last restore of \"{0}\"?",
            _backupWorld.Name);
        _restoreDetail.text = Lang.F(
            "El mundo vuelve a como estaba justo antes de restaurar (la copia del {0}): el anfitrión, los personajes y lo compartido. Lo de ahora también queda en una copia «antes de restaurar», por si quieres volver a esto.",
            "The world goes back to how it was right before restoring (the backup from {0}): the host, the characters and everything shared. The current state is also kept in a \"before restoring\" backup, in case you want to come back to this.",
            FormatDate(undo.Date));
        ShowPage(RestoreConfirmPage);
    }

    private void AskRestore(SavedCharacter character) {
        _restoreCharacter = character;
        _undoing = false;
        var date = FormatDate(_openBackup.Date);
        if (character == null) {
            _restoreQuestion.text = Lang.F("¿Volver «{0}» a la copia del {1}?", "Restore \"{0}\" to the backup from {1}?",
                _backupWorld.Name, date);
            _restoreDetail.text = Lang.T(
                "Vuelve todo: el mundo, tu personaje y los de tus amigos que había entonces. Los que llegaron después se quedan como están. Lo de ahora queda guardado en una copia «antes de restaurar», por si quieres deshacerlo.",
                "Everything goes back: the world, your character and your friends' characters from then. Anyone who arrived later stays as they are. The current state is kept in a \"before restoring\" backup, in case you want to undo it.");
        } else {
            _restoreQuestion.text = Lang.F("¿Volver a {0} a la copia del {1}?", "Restore {0} to the backup from {1}?",
                string.IsNullOrEmpty(character.Name) ? WorldStore.Short(character.Key) : character.Name, date);
            _restoreDetail.text = Lang.T(
                "Solo vuelve su personaje: el mundo y los demás se quedan como están. Lo de ahora queda guardado en una copia «antes de restaurar», por si quieres deshacerlo.",
                "Only their character goes back: the world and everyone else stay as they are. The current state is kept in a \"before restoring\" backup, in case you want to undo it.");
        }

        ShowPage(RestoreConfirmPage);
    }

    private void ConfirmRestore() {
        if (_backupWorld == null || _openBackup == null) {
            ShowPage(HostPage);
            return;
        }

        // Con el mundo abierto o la sala en marcha, el juego lo estaría guardando encima de lo restaurado
        if (CoopSaves.ActiveWorld != null || CoopRunner.Instance?.Session != null) {
            _restoreDetail.text = Lang.T("Cierra la partida antes de restaurar una copia: el mundo tiene que estar cerrado.",
                "Close the game before restoring a backup: the world has to be closed.");
            return;
        }

        // La ficha de ahora (nombre, código, ajustes): la de la lista pudo quedar vieja
        var world = WorldStore.ReadInfo(_backupWorld.Id) ?? _backupWorld;
        var result = _restoreCharacter == null
            ? WorldStore.RestoreWorld(world, _openBackup.Name)
            : WorldStore.RestoreCharacter(world, _openBackup.Name, _restoreCharacter.Key);
        // La página de mundos limpia su estado al mostrarse: el resultado se pone después
        ShowPage(HostPage);
        _hostStatus.text = RestoreMessage(result);
    }

    private static string RestoreMessage(RestoreResult result) => result switch {
        RestoreResult.Ok => Lang.T("Copia restaurada. Lo de antes quedó en una copia «antes de restaurar».",
            "Backup restored. The previous state was kept in a \"before restoring\" backup."),
        RestoreResult.NoUndoCopy => Lang.T(
            "No se restauró: no se pudo guardar antes lo de ahora en una copia «antes de restaurar». No se tocó nada (mira el registro del mod).",
            "Not restored: the current state could not be saved first in a \"before restoring\" backup. Nothing was changed (see the mod's log)."),
        RestoreResult.RolledBack => Lang.T(
            "La restauración falló a mitad y el mundo volvió a como estaba (mira el registro del mod).",
            "The restore failed halfway and the world went back to how it was (see the mod's log)."),
        RestoreResult.RollbackFailed => Lang.T(
            "La restauración falló y no se pudo dejar todo como estaba. Lo de antes está en la última copia «antes de restaurar» (mira el registro del mod).",
            "The restore failed and everything could not be put back. The previous state is in the latest \"before restoring\" backup (see the mod's log)."),
        RestoreResult.NewerVersion => Lang.T(
            "Esa copia o ese mundo se guardó con una versión más nueva del mod: actualiza el mod para restaurarlo.",
            "That backup or world was saved with a newer version of the mod: update the mod to restore it."),
        _ => Lang.T("No se pudo restaurar la copia (mira el registro del mod).",
            "The backup could not be restored (see the mod's log).")
    };

    /// <summary>Volver atrás desde las páginas de copias; false si la página no es de las suyas.</summary>
    private bool BackupsBack() {
        switch (CurrentPage) {
            case BackupsPage:
                ShowPage(HostPage);
                return true;
            case BackupDetailPage:
                ShowPage(BackupsPage);
                return true;
            case RestoreConfirmPage:
                ShowPage(_undoing ? BackupsPage : BackupDetailPage);
                return true;
            default:
                return CharactersBack();
        }
    }
}
