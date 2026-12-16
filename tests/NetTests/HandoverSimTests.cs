using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using SilksongCoop.Session;

namespace SilksongCoop.Tests;

/// <summary>
/// Simulador del traspaso de un enemigo con el host reenviándolo todo: recorre todos los órdenes posibles del reparto, los
/// golpes, el traspaso y los reenvíos, con el host en cada papel, y comprueba que cada golpe se cuenta exactamente una vez
/// en la vida con la que se queda el nuevo dueño. Usa la misma decisión (<see cref="HitRouting"/>) y la misma ventana
/// (<see cref="HitWindow"/>) que <c>EnemySync</c>; lo demás reproduce lo que hace el juego con cada mensaje:
/// <list type="bullet">
/// <item>el host procesa los mensajes en el orden en que le llegan y, al reenviarlos, se los da a sí mismo antes o después
/// que a los demás (lo que mande al procesarlo puede adelantar al original en un tercer PC);</item>
/// <item>cada PC recibe del host en orden (canal fiable y ordenado);</item>
/// <item>quien reparte se aplica el cambio a sí mismo justo después de mandarlo.</item>
/// </list>
/// Lo que no está: la espera del traspaso que se agota («sin traspaso») y los golpes demasiado viejos para la ventana.
/// </summary>
public static partial class Program {
    private static void RunHandoverSimTests() {
        Run("Traspaso simulado: cada golpe una vez, con el host en cada papel y en cada orden", HandoverSimAllOrders);
        Run("Traspaso simulado: el nuevo dueño pega durante el traspaso y su daño no se pierde", HandoverSimNewOwnerHits);
        Run("Traspaso simulado: sin la ventana, un golpe se contaría dos veces", HandoverSimNeedsWindow);
    }

    private const ushort SimHost = 1;

    private enum SimKind { Control, Hit, Handover }

    private sealed class SimMessage {
        public SimKind Kind;
        public ushort From;

        // Golpe
        public int HitId;
        public ushort Origin;
        public uint Seq;
        public ushort Addressee;

        // Traspaso
        public ushort To;
        public List<int> Applied;
        public HitWindow Window;

        // Reparto
        public ushort Controller;

        public SimMessage Clone() {
            var copy = (SimMessage) MemberwiseClone();
            copy.Applied = Applied != null ? new List<int>(Applied) : null;
            copy.Window = Window?.Clone();
            return copy;
        }

        public override string ToString() => Kind switch {
            SimKind.Control => $"C{From}>{Controller}",
            SimKind.Hit => $"H{HitId}:{Origin}.{Seq}@{Addressee}<{From}",
            _ => $"T{From}>{To}[{string.Join(",", Applied)}]"
        };
    }

    private sealed class SimPc {
        public ushort Id;
        public ushort Controller;
        public bool Puppet;
        public bool ReleasedHere;

        /// <summary>Golpes contados en la vida de aquí (lo que el traspaso lleva como «vida»).</summary>
        public List<int> Applied = new();

        public HitWindow Window = new();
        public List<SimMessage> Pending = new();
        public SimMessage Saved;
        public Queue<SimMessage> Down = new();
        public Queue<SimMessage> Up = new();
        public uint NextSeq = 1;

        public SimPc Clone() {
            var copy = (SimPc) MemberwiseClone();
            copy.Applied = new List<int>(Applied);
            copy.Window = Window.Clone();
            copy.Pending = Pending.ConvertAll(m => m.Clone());
            copy.Saved = Saved?.Clone();
            copy.Down = new Queue<SimMessage>(Down.ToArray().Select(m => m.Clone()));
            copy.Up = new Queue<SimMessage>(Up.ToArray().Select(m => m.Clone()));
            return copy;
        }

        public void Key(StringBuilder text) {
            text.Append(Id).Append(':').Append(Controller).Append(Puppet ? 'p' : 'o').Append(ReleasedHere ? 'r' : '-')
                .Append('[').Append(string.Join(",", Applied)).Append("]{").Append(string.Join(",", Pending)).Append('}')
                .Append(Saved != null ? "s" : "").Append("<").Append(string.Join(" ", Down)).Append("|")
                .Append(string.Join(" ", Up)).Append('>').Append(NextSeq).Append(';');
        }
    }

    /// <summary>Un golpe que hará alguien en algún momento.</summary>
    private struct SimPlannedHit {
        public int Id;
        public ushort By;
    }

    private sealed class SimWorld {
        public SortedDictionary<ushort, SimPc> Pcs = new();
        public ushort Scene; // quien reparte
        public ushort Old;
        public ushort New;
        public bool ControlSent;
        public bool HostFirst;
        public bool UseWindow = true;
        public SimPlannedHit[] Hits;
        public bool[] HitDone;

        public SimWorld Clone() {
            var copy = (SimWorld) MemberwiseClone();
            copy.Pcs = new SortedDictionary<ushort, SimPc>();
            foreach (var pair in Pcs) {
                copy.Pcs[pair.Key] = pair.Value.Clone();
            }

            copy.HitDone = (bool[]) HitDone.Clone();
            return copy;
        }

        public string Key() {
            var text = new StringBuilder();
            text.Append(ControlSent ? 'C' : 'c');
            foreach (var done in HitDone) {
                text.Append(done ? 'H' : 'h');
            }

            foreach (var pc in Pcs.Values) {
                pc.Key(text);
            }

            return text.ToString();
        }

        // ---------------------------------------------------------------------------------------------- envío

        /// <summary>Un PC manda: el host lo reenvía en el acto; los demás lo dejan en su cola hacia el host.</summary>
        public void Send(ushort from, SimMessage message) {
            message.From = from;
            if (from == SimHost) {
                Relay(message);
            } else {
                Pcs[from].Up.Enqueue(message);
            }
        }

        /// <summary>El host reenvía a todos los de la sala menos al remitente (a sí mismo, primero o último).</summary>
        public void Relay(SimMessage message) {
            var targets = new List<ushort>(Pcs.Keys);
            if (!HostFirst) {
                targets.Remove(SimHost);
                targets.Add(SimHost);
            }

            foreach (var target in targets) {
                if (target == message.From) {
                    continue;
                }

                if (target == SimHost) {
                    Handle(Pcs[SimHost], message.Clone());
                } else {
                    Pcs[target].Down.Enqueue(message.Clone());
                }
            }
        }

        // ---------------------------------------------------------------------------------------------- lógica

        public void Handle(SimPc pc, SimMessage message) {
            switch (message.Kind) {
                case SimKind.Control:
                    SetController(pc, message.Controller);
                    break;
                case SimKind.Hit:
                    OnHit(pc, message);
                    break;
                case SimKind.Handover:
                    if (message.To != pc.Id) {
                        return;
                    }

                    if (pc.Controller == pc.Id && pc.Puppet) {
                        TakeControl(pc, message);
                    } else {
                        pc.Saved = message;
                    }

                    break;
            }
        }

        private void SetController(SimPc pc, ushort controller) {
            if (pc.Controller == controller) {
                return;
            }

            var previous = pc.Controller;
            pc.Controller = controller;
            if (controller != pc.Id) {
                // Lo que guardé para mí se lo paso a quien lo mueve ahora (los demás los reenvía su destinatario)
                foreach (var hit in pc.Pending) {
                    if (hit.Addressee == pc.Id) {
                        Send(pc.Id, new SimMessage {
                            Kind = SimKind.Hit, HitId = hit.HitId, Origin = hit.Origin, Seq = hit.Seq, Addressee = controller
                        });
                    }
                }

                pc.Pending.Clear();
            }

            if (previous == pc.Id && controller != pc.Id && !pc.Puppet) {
                Send(pc.Id, new SimMessage {
                    Kind = SimKind.Handover, To = controller, Applied = new List<int>(pc.Applied), Window = pc.Window.Clone()
                });
                pc.Puppet = true;
                pc.ReleasedHere = true;
            } else if (controller == pc.Id && pc.Puppet) {
                pc.ReleasedHere = false;
                if (pc.Saved != null) {
                    TakeControl(pc, pc.Saved);
                }
            }
        }

        private void OnHit(SimPc pc, SimMessage message) {
            switch (HitRouting.Decide(pc.Id, message.Addressee, pc.Controller, pc.Puppet, pc.ReleasedHere)) {
                case HitRoute.Apply:
                    Apply(pc, message);
                    break;
                case HitRoute.Queue:
                    pc.Pending.Add(message);
                    break;
                case HitRoute.Forward:
                    Send(pc.Id, new SimMessage {
                        Kind = SimKind.Hit, HitId = message.HitId, Origin = message.Origin, Seq = message.Seq,
                        Addressee = pc.Controller
                    });
                    break;
            }
        }

        private void Apply(SimPc pc, SimMessage hit) {
            if (!UseWindow || pc.Window.Mark(hit.Origin, hit.Seq)) {
                pc.Applied.Add(hit.HitId);
            }
        }

        private void TakeControl(SimPc pc, SimMessage handover) {
            pc.Saved = null;
            pc.Puppet = false;
            // La vida del traspaso (con los golpes que ya cuenta) y su ventana, antes de los guardados
            pc.Applied = new List<int>(handover.Applied);
            pc.Window.Merge(handover.Window);
            var pending = pc.Pending;
            pc.Pending = new List<SimMessage>();
            foreach (var hit in pending) {
                Apply(pc, hit);
            }
        }

        /// <summary>Alguien pega: el dueño se lo cuenta en el acto; una marioneta manda el golpe (o se lo guarda si es suyo).</summary>
        public void DoHit(int index) {
            HitDone[index] = true;
            var plan = Hits[index];
            var pc = Pcs[plan.By];
            if (!pc.Puppet) {
                pc.Applied.Add(plan.Id);
                return;
            }

            var hit = new SimMessage {
                Kind = SimKind.Hit, HitId = plan.Id, Origin = pc.Id, Seq = pc.NextSeq++, Addressee = pc.Controller, From = pc.Id
            };
            if (pc.Controller == pc.Id) {
                // Espero el traspaso: nadie más lo aplicaría
                pc.Pending.Add(hit);
            } else {
                Send(pc.Id, hit);
            }
        }

        public void DoControl() {
            ControlSent = true;
            Send(Scene, new SimMessage { Kind = SimKind.Control, Controller = New });
            // Y en el que reparte, justo después de mandarlo
            SetController(Pcs[Scene], New);
        }
    }

    private static SimWorld NewSimWorld(ushort old, ushort @new, ushort scene, IEnumerable<ushort> pcs, bool hostFirst,
        SimPlannedHit[] hits) {
        var world = new SimWorld { Old = old, New = @new, Scene = scene, HostFirst = hostFirst, Hits = hits, HitDone = new bool[hits.Length] };
        foreach (var id in pcs) {
            world.Pcs[id] = new SimPc { Id = id, Controller = old, Puppet = id != old };
        }

        return world;
    }

    /// <summary>Recorre todos los órdenes; devuelve cuántos finales se vieron y el primero que falló (o null).</summary>
    private static string ExploreSim(SimWorld start, out int finals) {
        var seen = new HashSet<string>();
        var stack = new Stack<SimWorld>();
        stack.Push(start);
        finals = 0;
        while (stack.Count > 0) {
            var world = stack.Pop();
            if (!seen.Add(world.Key())) {
                continue;
            }

            var moved = false;
            if (!world.ControlSent) {
                var next = world.Clone();
                next.DoControl();
                stack.Push(next);
                moved = true;
            }

            for (var i = 0; i < world.Hits.Length; i++) {
                // Los golpes de un mismo PC salen en orden
                if (world.HitDone[i] || (i > 0 && world.Hits[i - 1].By == world.Hits[i].By && !world.HitDone[i - 1])) {
                    continue;
                }

                var next = world.Clone();
                next.DoHit(i);
                stack.Push(next);
                moved = true;
            }

            foreach (var id in world.Pcs.Keys) {
                if (id != SimHost && world.Pcs[id].Up.Count > 0) {
                    var next = world.Clone();
                    next.Relay(next.Pcs[id].Up.Dequeue());
                    stack.Push(next);
                    moved = true;
                }

                if (id != SimHost && world.Pcs[id].Down.Count > 0) {
                    var next = world.Clone();
                    var pc = next.Pcs[id];
                    next.Handle(pc, pc.Down.Dequeue());
                    stack.Push(next);
                    moved = true;
                }
            }

            if (moved) {
                continue;
            }

            finals++;
            var failure = CheckSimFinal(world);
            if (failure != null) {
                return failure + " — " + world.Key();
            }
        }

        return null;
    }

    private static string CheckSimFinal(SimWorld world) {
        var owner = world.Pcs[world.New];
        if (owner.Puppet || owner.Controller != world.New) {
            return $"{world.New} no llegó a moverlo";
        }

        foreach (var pc in world.Pcs.Values) {
            if (pc.Id != world.New && !pc.Puppet) {
                return $"{pc.Id} también lo mueve";
            }
        }

        foreach (var plan in world.Hits) {
            var count = owner.Applied.FindAll(id => id == plan.Id).Count;
            if (count != 1) {
                return $"el golpe {plan.Id} de {plan.By} se contó {count} veces";
            }
        }

        return null;
    }

    /// <summary>
    /// Reparto de papeles: O lo movía, N lo toma, S reparte y X pega. El host (1) es cada uno de ellos o ninguno; también
    /// con S = O, S = N y X = N.
    /// </summary>
    private static IEnumerable<(string Name, ushort O, ushort N, ushort S, ushort X, ushort[] Pcs)> SimCasts() {
        foreach (var variant in new[] { "distintos", "S=O", "S=N", "X=N" }) {
            var roles = new List<string> { "O", "N" };
            if (variant is not ("S=O" or "S=N")) {
                roles.Add("S");
            }

            if (variant != "X=N") {
                roles.Add("X");
            }

            foreach (var host in roles.Concat(new[] { "ninguno" })) {
                // El host es el 1; los demás, del 2 en adelante
                var ids = new Dictionary<string, ushort>();
                ushort next = 2;
                foreach (var role in roles) {
                    ids[role] = role == host ? SimHost : next++;
                }

                var pcs = new List<ushort>(ids.Values);
                if (host == "ninguno") {
                    pcs.Add(SimHost);
                }

                var o = ids["O"];
                var n = ids["N"];
                var s = variant switch { "S=O" => o, "S=N" => n, _ => ids["S"] };
                var x = variant == "X=N" ? n : ids["X"];
                yield return ($"host={host}, {variant}", o, n, s, x, pcs.ToArray());
            }
        }
    }

    private static void HandoverSimAllOrders() {
        var total = 0;
        foreach (var cast in SimCasts()) {
            foreach (var hostFirst in new[] { true, false }) {
                // Dos golpes de quien pega, que pueden caer antes, durante o después del cambio
                var hits = new[] { new SimPlannedHit { Id = 1, By = cast.X }, new SimPlannedHit { Id = 2, By = cast.X } };
                var world = NewSimWorld(cast.O, cast.N, cast.S, cast.Pcs, hostFirst, hits);
                var failure = ExploreSim(world, out var finals);
                Assert(failure == null, $"{cast.Name}, host {(hostFirst ? "primero" : "último")}: {failure}");
                Assert(finals > 0, $"{cast.Name}: no se exploró nada");
                total += finals;
            }
        }

        Console.Write($"[{total} finales] ");
    }

    private static void HandoverSimNewOwnerHits() {
        // El nuevo dueño y otro pegan a la vez, con el host en cada papel
        var total = 0;
        foreach (var cast in SimCasts()) {
            if (cast.X == cast.N) {
                continue;
            }

            foreach (var hostFirst in new[] { true, false }) {
                var hits = new[] { new SimPlannedHit { Id = 1, By = cast.N }, new SimPlannedHit { Id = 2, By = cast.X } };
                var world = NewSimWorld(cast.O, cast.N, cast.S, cast.Pcs, hostFirst, hits);
                var failure = ExploreSim(world, out var finals);
                Assert(failure == null, $"{cast.Name}, host {(hostFirst ? "primero" : "último")}: {failure}");
                total += finals;
            }
        }

        Console.Write($"[{total} finales] ");
    }

    private static void HandoverSimNeedsWindow() {
        // Sin la ventana el simulador tiene que encontrar algún doble: si no, no prueba nada
        var found = false;
        foreach (var cast in SimCasts()) {
            var hits = new[] { new SimPlannedHit { Id = 1, By = cast.X } };
            var world = NewSimWorld(cast.O, cast.N, cast.S, cast.Pcs, true, hits);
            world.UseWindow = false;
            if (ExploreSim(world, out _) is { } failure && failure.Contains("2 veces")) {
                found = true;
                break;
            }
        }

        Assert(found, "sin la ventana no apareció ningún golpe doble: el simulador no ve el problema");
    }
}
