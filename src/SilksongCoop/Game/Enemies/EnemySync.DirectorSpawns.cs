using System;
using HutongGames.PlayMaker;
using System.Collections.Generic;
using SilksongCoop.Net;
using SilksongCoop.Session;
using SilksongCoop.Util;
using UnityEngine;

namespace SilksongCoop.Game.Enemies;

/// <summary>
/// Lo que crean los jefes de la sala (las llamas que invoca el Padre de la Llama). Quien sigue al director pasa por los
/// mismos estados y crea su propia copia, pero su FSM busca a la Hornet de su PC: cada PC veía las llamas ir hacia su
/// propia Hornet y explotar en otro sitio.
/// <list type="bullet">
/// <item>Lo creado mientras entra en un estado se apunta con un número de orden y el nombre del objeto.</item>
/// <item>El PC que corre el director manda cada pocos frames dónde está cada copia, su velocidad, si está encendida y qué
/// hijos tiene encendidos (las llamas y la explosión).</item>
/// <item>Quien lo sigue empareja cada número nuevo con su copia más vieja del mismo nombre que aún no tenga pareja: los
/// PC no crean siempre lo mismo (el que sigue llega a crear dos llamas por cada una del otro), así que el orden solo no
/// sirve. Esa copia ya no decide nada: sus FSM no avanzan con sus propios eventos, entra en el mismo estado que la del
/// otro PC (así hace sus animaciones, partículas, explosión y sonidos, que pone la FSM al entrar en cada estado) y cada
/// frame se pone donde va la otra. Apagar sus FSM la dejaba congelada en su primera animación. Su daño sigue: lo que se
/// ve también quema a la Hornet de ese PC.</item>
/// <item>Cada objeto lo mueve hasta que termina el PC que lo creó corriendo el director (<see cref="DirectorSpawn.Own"/>),
/// aunque el director pase a otro PC a mitad (los turnos de un jefe lo pasan cada pocos segundos). Soltar en el PC nuevo
/// las copias en vuelo dejaba su FSM atascada (sus esperas ya habían pasado con los eventos bloqueados): una campana subía
/// sin fin y las copias nuevas del otro PC se emparejaban con ella.</item>
/// </list>
/// </summary>
internal sealed partial class EnemySync {
    /// <summary>Dónde está lo que creó un director de la sala (del PC que lo creó).</summary>
    public const MessageType DirectorSpawnsMessage = (MessageType) 76;

    /// <summary>Lo creado que se sigue como mucho por director (lo más nuevo).</summary>
    private const int MaxDirectorSpawns = 24;

    /// <summary>Hijos de lo creado que se encienden igual (bits de un ulong).</summary>
    private const int MaxSpawnChildren = 64;

    private const float DirectorSpawnInterval = 1f / 30f;

    /// <summary>Bytes de cada copia en el mensaje: orden, encendida, posición, giro, velocidad e hijos.</summary>
    private const int DirectorSpawnBytes = 2 + 4 + 4 + 1 + 4 * 5 + 8;

    /// <summary>La FSM que decide el aspecto de lo creado (la de las llamas se llama así); si no hay, la primera.</summary>
    private const string SpawnMainFsm = "Control";

    /// <summary>Lo más que se adelanta lo creado con su velocidad mientras no llega dónde está (un mensaje perdido).</summary>
    private const float SpawnExtrapolateSeconds = 0.1f;

    /// <summary>FSM de lo creado que mueve otro PC: no avanzan con sus propios eventos.</summary>
    private static readonly HashSet<Fsm> PuppetSpawnFsms = new();

    /// <summary>Se está poniendo lo creado en el estado del otro PC (sus eventos pasan).</summary>
    private static bool _applyingSpawnState;

    /// <summary>Lo creado que solo suena: no se ve ni hace daño, y apagarlo en quien sigue cortaría el sonido.</summary>
    private const string AudioSpawnPrefix = "Audio Player";

    /// <summary>Una copia que mueve otro PC y de la que no llega nada en este tiempo se apaga (ese PC se fue de la sala).</summary>
    private const float StalePuppetSpawnSeconds = 1f;

    /// <summary>
    /// Lo creado que lleva este tiempo apagado terminó: sale de la lista. El pool lo reutiliza después para otra cosa, y
    /// seguir mandándolo movía lo nuevo como si fuera lo viejo.
    /// </summary>
    private const float FinishedSpawnSeconds = 1.5f;

    private sealed class DirectorSpawn {
        public ushort Seq;

        /// <summary>
        /// Lo creó este PC corriendo el director: lo mueve su FSM y se manda a los demás hasta que termina, aunque el
        /// director pase a otro PC.
        /// </summary>
        public bool Own;

        /// <summary>En quien sigue: el número del otro PC con el que se emparejó (-1: ninguno todavía).</summary>
        public int Remote = -1;

        /// <summary>El PC de <see cref="Remote"/>.</summary>
        public ushort RemoteFrom;

        /// <summary>Desde cuándo está apagado (-1: encendido).</summary>
        public float InactiveSince = -1f;

        public uint NameHash;

        /// <summary>En quien sigue: se apagó por no tener pareja (ya no se empareja).</summary>
        public bool Hidden;

        public GameObject Go;
        public Rigidbody2D Body;
        public Transform[] Children;

        /// <summary>En quien sigue: ya lo mueve el otro PC.</summary>
        public bool Puppet;

        public PlayMakerFSM MainFsm;

        /// <summary>En quien sigue: el estado del otro PC en el que ya se puso.</summary>
        public uint AppliedState;

        public Vector2 TargetPosition;
        public Vector2 TargetVelocity;
        public float TargetRotation;
        public float SampledAt;

        public float CreatedAt;
    }

    /// <summary>
    /// En quien sigue, lo que creó y no llegó del PC que corre el director en este tiempo se apaga: es de más (este PC
    /// pasó una vez más por el estado que lo crea) y, con su FSM, iría a por la Hornet de aquí.
    /// </summary>
    private const float UnmatchedSpawnSeconds = 1f;

    private int _directorSpawnsHidden;

    /// <summary>El director de la sala que está entrando en un estado (lo que se cree ahora es suyo).</summary>
    private static Director _spawningDirector;

    /// <summary>
    /// Cuántos contextos de enemigo había (<see cref="ContextStack"/>) al entrar <see cref="_spawningDirector"/> en su
    /// estado. Si sigue igual, lo que pasa lo hace el propio estado del director y no una FSM de enemigo que corre dentro.
    /// </summary>
    private static int _spawningDepth = -1;

    /// <summary>Lo de <see cref="_spawningDepth"/> de fuera, junto a <see cref="SpawningStack"/>.</summary>
    private static readonly Stack<int> SpawningDepthStack = new();

    /// <summary>
    /// Lo hace ahora el propio estado de un director de la sala. Quien lo sigue entra en el mismo estado y lo hace también,
    /// así que no es del enemigo de <see cref="_context"/> (el jefe que le mandó el evento): mandarlo como suyo lo duplicaba.
    /// </summary>
    private static bool InDirectorOwnState => _spawningDirector != null && ContextStack.Count == _spawningDepth;

    /// <summary>Lo creado que se apunta en el log por director (para comparar el orden entre los PC).</summary>
    private const int SpawnLogLimit = 40;

    /// <summary>El estado en el que está entrando <see cref="_spawningDirector"/>.</summary>
    private static string _spawningState;

    private float _nextDirectorSpawns;
    private int _directorSpawnsShown;

    /// <summary>Lo creado por el director que está entrando en un estado, en cualquier PC.</summary>
    private static void NoteDirectorSpawn(GameObject created) {
        var director = _spawningDirector;
        if (director == null || created == null || _spawningRemote ||
            created.name.StartsWith(AudioSpawnPrefix, StringComparison.Ordinal)) {
            return;
        }

        try {
            director.Spawns ??= new List<DirectorSpawn>();
            var spawns = director.Spawns;
            // El pool reutiliza objetos, también entre directores (las dos campanas de la Viuda): si ya estaba en alguna
            // lista, era de un lanzamiento terminado
            var all = _current?._directors;
            if (all != null) {
                foreach (var other in all) {
                    other.Spawns?.RemoveAll(s => s.Go == created || s.Go == null);
                }
            } else {
                spawns.RemoveAll(s => s.Go == created || s.Go == null);
            }

            if (spawns.Count >= MaxDirectorSpawns) {
                spawns.RemoveAt(0);
            }

            var children = new List<Transform>();
            foreach (var child in created.GetComponentsInChildren<Transform>(true)) {
                if (child != created.transform && children.Count < MaxSpawnChildren) {
                    children.Add(child);
                }
            }

            // Si en este PC era la marioneta de un lanzamiento viejo, vuelve a decidir hasta que llegue el nuevo
            PlayMakerFSM main = null;
            foreach (var fsm in created.GetComponents<PlayMakerFSM>()) {
                PuppetSpawnFsms.Remove(fsm.Fsm);
                if (main == null || fsm.FsmName == SpawnMainFsm) {
                    main = fsm;
                }
            }

            if (director.SpawnSeq < SpawnLogLimit) {
                Log.Info($"{director.Go?.name} creó #{director.SpawnSeq} {created.name} en {_spawningState} @{(Vector2) created.transform.position}");
            }

            // El pool reutiliza los objetos: si era de un lanzamiento viejo, ese número ya no es este objeto (seguir
            // mandándolo hacía que quien sigue emparejara su copia nueva con la vieja, guardada fuera de la sala)
            spawns.RemoveAll(s => s.Go == created);
            spawns.Add(new DirectorSpawn {
                Seq = director.SpawnSeq++,
                Own = director.WasLeading,
                NameHash = EnemyFrame.Hash(created.name),
                Go = created,
                Body = created.GetComponent<Rigidbody2D>(),
                MainFsm = main,
                Children = children.ToArray(),
                CreatedAt = Time.unscaledTime
            });
        } catch (Exception e) {
            Log.Warn($"Lo creado por {director.Go?.name}: {e.Message}");
        }
    }

    private static ulong ChildBits(Transform[] children) {
        ulong bits = 0;
        for (var i = 0; i < children.Length; i++) {
            if (children[i] != null && children[i].gameObject.activeSelf) {
                bits |= 1UL << i;
            }
        }

        return bits;
    }

    /// <summary>En el PC que corre los directores de la sala: dónde está lo que crearon.</summary>
    private void SendDirectorSpawns(float now) {
        if (_session == null || _directors.Count == 0) {
            return;
        }

        HideUnmatchedSpawns(now);
        DrivePuppetSpawns(now);
        if (!_session.CanSend || now < _nextDirectorSpawns) {
            return;
        }

        _nextDirectorSpawns = now + DirectorSpawnInterval;
        foreach (var director in _directors) {
            if (director.Lead != null || director.Spawns == null || director.Spawns.Count == 0) {
                continue;
            }

            director.Spawns.RemoveAll(s => s.Go == null);
            var own = 0;
            foreach (var spawn in director.Spawns) {
                own += spawn.Own ? 1 : 0;
            }

            if (own == 0) {
                continue;
            }

            var writer = _session.Begin(DirectorSpawnsMessage);
            writer.WriteUShort(_sceneHash);
            writer.WriteUInt(director.Id);
            writer.WriteByte((byte) own);
            foreach (var spawn in director.Spawns) {
                if (!spawn.Own) {
                    continue;
                }

                var t = spawn.Go.transform;
                var velocity = spawn.Body != null ? spawn.Body.linearVelocity : Vector2.zero;
                writer.WriteUShort(spawn.Seq);
                writer.WriteUInt(spawn.NameHash);
                writer.WriteUInt(spawn.MainFsm != null ? EnemyFrame.Hash(spawn.MainFsm.ActiveStateName ?? "") : 0u);
                writer.WriteByte((byte) (spawn.Go.activeSelf ? 1 : 0));
                writer.WriteFloat(t.position.x);
                writer.WriteFloat(t.position.y);
                writer.WriteFloat(t.eulerAngles.z);
                writer.WriteFloat(velocity.x);
                writer.WriteFloat(velocity.y);
                writer.WriteULong(ChildBits(spawn.Children));
            }

            _session.End();
        }
    }

    /// <summary>
    /// Copias de aquí que sobran: las hechas siguiendo al director que no se emparejaron a tiempo, y las marionetas de un
    /// PC del que ya no llega nada. Lo propio (<see cref="DirectorSpawn.Own"/>) sigue con su FSM.
    /// </summary>
    private void HideUnmatchedSpawns(float now) {
        foreach (var director in _directors) {
            if (director.Lead != null || director.Spawns == null) {
                continue;
            }

            RemoveFinished(director.Spawns, now);
            foreach (var spawn in director.Spawns) {
                if (spawn.Puppet && spawn.Go != null && spawn.Go.activeSelf && now - spawn.SampledAt > StalePuppetSpawnSeconds) {
                    spawn.Go.SetActive(false);
                    _directorSpawnsHidden++;
                    if (spawn.Seq < SpawnLogLimit) {
                        Log.Info($"#{spawn.Seq} {spawn.Go.name}: ya no llega del PC de {spawn.RemoteFrom}, se apaga");
                    }

                    continue;
                }

                if (!spawn.Own && !spawn.Puppet && !spawn.Hidden && spawn.Go != null && now - spawn.CreatedAt > UnmatchedSpawnSeconds) {
                    spawn.Hidden = true;
                    if (!spawn.Go.activeSelf) {
                        continue;
                    }

                    if (spawn.Seq < SpawnLogLimit) {
                        Log.Info($"#{spawn.Seq} {spawn.Go.name}: no llegó del otro PC, se apaga");
                    }

                    spawn.Go.SetActive(false);
                    _directorSpawnsHidden++;
                }
            }
        }
    }

    /// <summary>Ya no existe, o lleva <see cref="FinishedSpawnSeconds"/> apagado (lo de quien lo creó también se mandó apagado).</summary>
    /// <summary>Como RemoveAll con <see cref="Finished"/>, sin crear un delegado cada frame (mismo orden y mismas llamadas).</summary>
    private static void RemoveFinished(List<DirectorSpawn> spawns, float now) {
        var kept = 0;
        for (var i = 0; i < spawns.Count; i++) {
            var spawn = spawns[i];
            if (!Finished(spawn, now)) {
                spawns[kept++] = spawn;
            }
        }

        if (kept < spawns.Count) {
            spawns.RemoveRange(kept, spawns.Count - kept);
        }
    }

    /// <summary>La copia de aquí ya emparejada con ese número de ese PC (como List.Find, sin crear un delegado).</summary>
    private static DirectorSpawn FindPaired(List<DirectorSpawn> spawns, ushort seq, ushort from) {
        foreach (var spawn in spawns) {
            if (spawn.Remote == seq && spawn.RemoteFrom == from && spawn.Go != null) {
                return spawn;
            }
        }

        return null;
    }

    private static bool Finished(DirectorSpawn spawn, float now) {
        if (spawn.Go == null) {
            return true;
        }

        if (spawn.Go.activeSelf) {
            spawn.InactiveSince = -1f;
            return false;
        }

        if (spawn.InactiveSince < 0f) {
            spawn.InactiveSince = now;
        }

        return now - spawn.InactiveSince > FinishedSpawnSeconds;
    }

    private void OnDirectorSpawns(SessionPlayer from, PacketReader reader) {
        if (reader.Remaining < 7) {
            return;
        }

        var scene = reader.ReadUShort();
        var id = reader.ReadUInt();
        var count = reader.ReadByte();
        if (!InMyScene(from, scene) || count > MaxDirectorSpawns || reader.Remaining < count * DirectorSpawnBytes) {
            return;
        }

        Director director = null;
        foreach (var candidate in _directors) {
            if (candidate.Id == id && candidate.Lead == null) {
                director = candidate;
                break;
            }
        }

        for (var i = 0; i < count; i++) {
            var seq = reader.ReadUShort();
            var nameHash = reader.ReadUInt();
            var stateHash = reader.ReadUInt();
            var active = reader.ReadByte() != 0;
            var x = reader.ReadFloat();
            var y = reader.ReadFloat();
            var rotation = reader.ReadFloat();
            var vx = reader.ReadFloat();
            var vy = reader.ReadFloat();
            var bits = reader.ReadULong();
            if (director?.Spawns == null || !Finite(x) || !Finite(y) || !Finite(rotation) || !Finite(vx) || !Finite(vy) ||
                Mathf.Abs(x) > 100000f || Mathf.Abs(y) > 100000f) {
                continue;
            }

            // Lo ya emparejado sigue a su PC aunque el director haya cambiado de manos. Lo nuevo se empareja solo
            // siguiendo al director, y lo apagado allí (vuelto al pool) no: una copia nueva de aquí se iría con lo viejo
            var spawn = FindPaired(director.Spawns, seq, from.Id);
            if (spawn == null && active && director.Following && !Leads(director)) {
                spawn = PairSpawn(director, seq, nameHash, from.Id);
            }

            if (spawn == null) {
                continue;
            }

            try {
                ApplyDirectorSpawn(spawn, active, stateHash, new Vector2(x, y), rotation, new Vector2(vx, vy), bits);
            } catch (Exception e) {
                Log.Warn($"Lo creado por {director.Go?.name} (#{seq}): {e.Message}");
            }
        }
    }

    /// <summary>La copia más vieja de aquí con ese nombre que no es propia, no tiene pareja ni se apagó por sobrar.</summary>
    private static DirectorSpawn PairSpawn(Director director, ushort seq, uint nameHash, ushort from) {
        foreach (var spawn in director.Spawns) {
            if (!spawn.Own && spawn.Remote < 0 && !spawn.Hidden && spawn.NameHash == nameHash && spawn.Go != null) {
                spawn.Remote = seq;
                spawn.RemoteFrom = from;
                return spawn;
            }
        }

        return null;
    }

    private void ApplyDirectorSpawn(DirectorSpawn spawn, bool active, uint state, Vector2 position, float rotation,
        Vector2 velocity, ulong bits) {
        var go = spawn.Go;
        if (!spawn.Puppet) {
            // Ya no decide nada aquí: lo mueve el PC que corre el director
            foreach (var fsm in go.GetComponents<PlayMakerFSM>()) {
                PuppetSpawnFsms.Add(fsm.Fsm);
            }

            spawn.Puppet = true;
            _directorSpawnsShown++;
            if (spawn.Seq < SpawnLogLimit) {
                Log.Info($"#{spawn.Seq} {go.name}: lo mueve el otro PC (su #{spawn.Remote}), de {(Vector2) go.transform.position} a {position}");
            }
        }

        if (go.activeSelf != active) {
            go.SetActive(active);
        }

        if (!active) {
            return;
        }

        spawn.TargetPosition = position;
        spawn.TargetVelocity = velocity;
        spawn.TargetRotation = rotation;
        spawn.SampledAt = Time.unscaledTime;
        PoseSpawn(spawn, 0f);
        ApplySpawnState(spawn, state);

        for (var i = 0; i < spawn.Children.Length; i++) {
            var child = spawn.Children[i];
            var on = (bits & (1UL << i)) != 0;
            if (child != null && child.gameObject.activeSelf != on) {
                child.gameObject.SetActive(on);
            }
        }
    }

    /// <summary>Entra en el estado del otro PC: lo que hace al entrar (animación, partículas, sonido) se ve también aquí.</summary>
    private static void ApplySpawnState(DirectorSpawn spawn, uint state) {
        var fsm = spawn.MainFsm;
        if (state == 0 || state == spawn.AppliedState || fsm == null || !fsm.enabled) {
            return;
        }

        spawn.AppliedState = state;
        if (EnemyFrame.Hash(fsm.ActiveStateName ?? "") == state) {
            return;
        }

        foreach (var candidate in fsm.FsmStates) {
            if (EnemyFrame.Hash(candidate.Name) != state) {
                continue;
            }

            _applyingSpawnState = true;
            try {
                fsm.SetState(candidate.Name);
            } catch (Exception e) {
                Log.Warn($"{spawn.Go.name} (#{spawn.Seq}) al estado {candidate.Name}: {e.Message}");
            } finally {
                _applyingSpawnState = false;
            }

            return;
        }
    }

    /// <summary>Cada frame, lo creado que mueve otro PC va donde va allí (su FSM sigue empujándolo hacia la Hornet de aquí).</summary>
    private void DrivePuppetSpawns(float now) {
        foreach (var director in _directors) {
            if (director.Spawns == null) {
                continue;
            }

            foreach (var spawn in director.Spawns) {
                if (spawn.Puppet && spawn.Go != null && spawn.Go.activeSelf) {
                    PoseSpawn(spawn, Mathf.Min(now - spawn.SampledAt, SpawnExtrapolateSeconds));
                }
            }
        }
    }

    private static void PoseSpawn(DirectorSpawn spawn, float ahead) {
        var t = spawn.Go.transform;
        var position = spawn.TargetPosition + spawn.TargetVelocity * Mathf.Max(ahead, 0f);
        t.position = new Vector3(position.x, position.y, t.position.z);
        t.rotation = Quaternion.Euler(0f, 0f, spawn.TargetRotation);
        if (spawn.Body != null) {
            spawn.Body.linearVelocity = spawn.TargetVelocity;
        }
    }

    /// <summary>Lo creado que mueve otro PC no avanza con sus propios eventos (esperas, choques, la Hornet de aquí).</summary>
    private static bool BlocksSpawnEvent(Fsm fsm) =>
        !_applyingSpawnState && PuppetSpawnFsms.Count > 0 && fsm != null && PuppetSpawnFsms.Contains(fsm);
}
