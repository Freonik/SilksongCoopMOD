using System;
using System.Collections.Generic;
using System.Linq;
using SilksongCoop.Game;
using SilksongCoop.Game.World;
using SilksongCoop.Util;
using UnityEngine;
using UnityEngine.UI;

namespace SilksongCoop.UI;

/// <summary>
/// Personajes guardados de un mundo que no son el del anfitrión, desde su página de copias: si alguien reinstala y pierde
/// su clave de jugador, su personaje de antes queda aquí y el anfitrión lo reasigna. «Es mío» cambia el de la partida por
/// el elegido; «Para el próximo que entre sin personaje» lo deja para el primer invitado que llegue sin uno. Las dos cosas
/// hacen antes una copia «antes de restaurar» y solo con el mundo cerrado.
/// </summary>
internal sealed partial class MultiplayerMenu {
    private const int CharactersPage = 14;
    private const int CharacterConfirmPage = 15;

    private GameObject _charactersList;
    private Text _charactersTitle;
    private Text _characterQuestion;
    private Text _characterDetail;

    private List<SavedCharacter> _stored = new();
    private int _storedOffset;

    /// <summary>Mensaje del último cambio (o del motivo de no hacerlo), sobre la lista.</summary>
    private string _charactersStatus = string.Empty;

    /// <summary>Personaje sobre el que se pide confirmar, y si la acción es «Es mío» (true) o «Para el próximo» (false).</summary>
    private SavedCharacter _pendingCharacter;
    private bool _pendingTake;

    private void BuildCharacterPages() {
        var list = NewPage(CharactersPage, menu: true);
        _charactersTitle = AddText(list, string.Empty, HeadingSize, title: true);
        _charactersList = AddList(list, "StoredCharacters");

        var confirm = NewPage(CharacterConfirmPage, menu: true);
        AddText(confirm, Lang.T("¿Cambiar este personaje?", "Change this character?"), HeadingSize, title: true);
        _characterQuestion = AddParagraph(confirm, InfoSize);
        _characterDetail = AddParagraph(confirm, InfoSize);
        var buttons = AddMenuRow(confirm, "CharacterButtons", spacing: LeftRowSpacing);
        AddButton(buttons, Lang.T("Cancelar", "Cancel"), () => ShowPage(CharactersPage));
        AddButton(buttons, Lang.T("Confirmar", "Confirm"), ConfirmCharacter);
    }

    /// <summary>Desde la lista de copias: abre los personajes guardados del mundo.</summary>
    private void OpenCharacters() {
        _storedOffset = 0;
        _charactersStatus = string.Empty;
        RefreshCharacters();
        ShowPage(CharactersPage);
    }

    private void RefreshCharacters() {
        Clear(_charactersList);
        _charactersTitle.text = Lang.F("Personajes de «{0}»", "Characters of \"{0}\"", _backupWorld.Name);
        // También el guardado con la clave propia: ahí queda el personaje anterior del anfitrión tras «Es mío»
        _stored = WorldStore.ReadStoredCharacters(_backupWorld.Id, null);

        if (_charactersStatus.Length > 0) {
            AddParagraph(_charactersList, InfoSize, natural: true).text = _charactersStatus;
        }

        var waiting = HostCharacters.HasClaimable(_backupWorld.Id);
        if (waiting) {
            AddParagraph(_charactersList, InfoSize, natural: true).text = Lang.T(
                "Ya hay un personaje esperando a quien entre sin personaje: hasta que alguien lo reclame no se puede dejar otro.",
                "A character is already waiting for whoever joins without one: no other can be left until someone claims it.");
        }

        if (_stored.Count == 0) {
            AddText(_charactersList, Lang.T("No hay otros personajes guardados en este mundo.",
                "There are no other saved characters in this world."), InfoSize);
        }

        // Por páginas, como el detalle de las copias: pueden quedar los de muchos amigos
        _storedOffset = Math.Min(_storedOffset, Math.Max(0, _stored.Count - 1));
        foreach (var character in _stored.Skip(_storedOffset).Take(CharactersPerPage)) {
            var target = character;
            var newer = character.NewerVersion ? "  ·  " + NewerVersionLabel() : string.Empty;
            // Nombre y fecha pueden no caber en una línea: párrafo, que crece hacia abajo en vez de cortarse
            var label = AddParagraph(_charactersList, InfoSize);
            label.text = StoredName(character) + newer;
            label.color = new Color(1f, 0.95f, 0.75f, 0.95f);
            AddParagraph(_charactersList, InfoSize, natural: true).text = SummaryText(character.Summary);
            if (character.NewerVersion) {
                continue;
            }

            var row = AddMenuRow(_charactersList, "StoredCharacter", spacing: LeftRowSpacing);
            AddButton(row, Lang.T("Es mío", "It's mine"), () => AskCharacter(target, true));
            // El que ya espera a quien entre sin personaje no se vuelve a dejar; y solo cabe uno esperando
            if (character.Extra == null && !waiting) {
                AddButton(row, Lang.T("Para el próximo que entre sin personaje", "For the next one who joins without a character"),
                    () => AskCharacter(target, false));
            }
        }

        var controls = AddMenuRow(_charactersList, "StoredControls", spacing: LeftRowSpacing);
        if (_storedOffset > 0) {
            AddButton(controls, Lang.T("Anteriores", "Previous"), () => {
                _storedOffset = Math.Max(0, _storedOffset - CharactersPerPage);
                RefreshCharacters();
                SelectFirst();
            });
        }

        if (_storedOffset + CharactersPerPage < _stored.Count) {
            AddButton(controls, Lang.T("Siguientes", "Next"), () => {
                _storedOffset += CharactersPerPage;
                RefreshCharacters();
                SelectFirst();
            });
        }
    }

    private static string StoredName(SavedCharacter character) {
        var date = FormatDate(character.LastSaved);
        return character.Extra switch {
            HostCharacters.PreviousHostExtra => Lang.F(
                "Personaje del anfitrión anterior (espera a quien entre sin personaje)  ·  guardado el {0}",
                "Previous host's character (waiting for whoever joins without one)  ·  saved {0}", date),
            HostCharacters.ClaimableExtra => Lang.F(
                "Personaje dejado para el próximo (espera a quien entre sin personaje)  ·  guardado el {0}",
                "Character left for the next one (waiting for whoever joins without one)  ·  saved {0}", date),
            _ when character.Key == Settings.Current.PlayerKey => Lang.F("Tu personaje anterior  ·  guardado el {0}",
                "Your previous character  ·  saved {0}", date),
            _ => CharacterName(character)
        };
    }

    /// <summary>Cómo se llama un personaje en las preguntas de confirmación.</summary>
    private static string ShortStoredName(SavedCharacter character) => character.Extra != null
        ? Lang.T("el personaje que espera", "the waiting character")
        : string.IsNullOrEmpty(character.Name) ? WorldStore.Short(character.Key) : character.Name;

    private void AskCharacter(SavedCharacter character, bool take) {
        if (WorldIsOpen()) {
            _charactersStatus = NeedClosedWorldText();
            RefreshCharacters();
            SelectFirst();
            return;
        }

        _pendingCharacter = character;
        _pendingTake = take;
        var name = ShortStoredName(character);
        if (take) {
            _characterQuestion.text = Lang.F("¿Quedarte con {0} como tu personaje?", "Take {0} as your character?", name);
            _characterDetail.text = Lang.T(
                "Tu personaje de ahora pasa a la lista de personajes guardados del mundo y este ocupa su lugar en la partida. Antes se hace una copia «antes de restaurar», por si quieres deshacerlo.",
                "Your current character goes to the world's list of saved characters and this one takes its place in the game. A \"before restoring\" backup is made first, in case you want to undo it.");
        } else {
            _characterQuestion.text = Lang.F("¿Dejar a {0} para el próximo que entre sin personaje?",
                "Leave {0} for the next one who joins without a character?", name);
            _characterDetail.text = Lang.T(
                "El primer invitado que entre sin personaje propio, o con uno casi nuevo (menos de 30 minutos jugados), se queda con este. Si quien lo usaba entra otra vez, tendrá uno nuevo. Antes se hace una copia «antes de restaurar», por si quieres deshacerlo.",
                "The first guest who joins without a character of their own, or with an almost new one (under 30 minutes played), gets this one. If whoever used it joins again, they will get a new one. A \"before restoring\" backup is made first, in case you want to undo it.");
        }

        ShowPage(CharacterConfirmPage);
    }

    private static bool WorldIsOpen() => CoopSaves.ActiveWorld != null || CoopRunner.Instance?.Session != null;

    private static string NeedClosedWorldText() => Lang.T(
        "Cierra la partida antes de cambiar personajes: el mundo tiene que estar cerrado.",
        "Close the game before changing characters: the world has to be closed.");

    private void ConfirmCharacter() {
        if (_backupWorld == null || _pendingCharacter == null) {
            ShowPage(HostPage);
            return;
        }

        // Con el mundo abierto, el juego lo estaría guardando encima del cambio
        if (WorldIsOpen()) {
            _characterDetail.text = NeedClosedWorldText();
            return;
        }

        // La ficha de ahora (dueño, ajustes): la de la lista pudo quedar vieja
        var world = WorldStore.ReadInfo(_backupWorld.Id) ?? _backupWorld;
        var result = _pendingTake
            ? HostCharacters.TakeStored(world, _pendingCharacter)
            : HostCharacters.LeaveForNext(world, _pendingCharacter);
        _backupWorld = world;
        _charactersStatus = CharacterMessage(result, _pendingTake);
        _storedOffset = 0;
        RefreshCharacters();
        ShowPage(CharactersPage);
    }

    private static string CharacterMessage(RestoreResult result, bool take) => result switch {
        RestoreResult.Ok when take => Lang.T(
            "Listo: ahora tu personaje en este mundo es el que elegiste. El de antes quedó en esta lista. Lo de antes también está en una copia «antes de restaurar».",
            "Done: your character in this world is now the one you chose. The previous one is in this list. The previous state is also in a \"before restoring\" backup."),
        RestoreResult.Ok => Lang.T(
            "Listo: el primer invitado que entre sin personaje se queda con ese personaje. Lo de antes está en una copia «antes de restaurar».",
            "Done: the first guest who joins without a character gets that character. The previous state is in a \"before restoring\" backup."),
        RestoreResult.ClaimPending => Lang.T(
            "No se hizo: ya hay un personaje esperando a quien entre sin personaje.",
            "Nothing was done: a character is already waiting for whoever joins without one."),
        RestoreResult.NoUndoCopy => Lang.T(
            "No se cambió nada: no se pudo guardar antes lo de ahora en una copia «antes de restaurar» (mira el registro del mod).",
            "Nothing was changed: the current state could not be saved first in a \"before restoring\" backup (see the mod's log)."),
        RestoreResult.NotFound => Lang.T("No se pudo hacer el cambio (mira el registro del mod).",
            "The change could not be made (see the mod's log)."),
        _ => RestoreMessage(result)
    };

    /// <summary>Volver atrás desde las páginas de personajes; false si la página no es de las suyas.</summary>
    private bool CharactersBack() {
        switch (CurrentPage) {
            case CharactersPage:
                // «Es mío» y «Para el próximo» hacen una copia «antes de restaurar»: la lista de copias se lee otra vez (la
                // que había era de antes del cambio y no tenía esa copia ni «Deshacer la última restauración»)
                if (_backupWorld != null) {
                    _backups = WorldStore.ListBackups(_backupWorld.Id);
                    _backupsOffset = 0;
                    RefreshBackups();
                }

                ShowPage(BackupsPage);
                return true;
            case CharacterConfirmPage:
                ShowPage(CharactersPage);
                return true;
            default:
                return false;
        }
    }
}
