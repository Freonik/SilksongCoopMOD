# Design: exactly-once hits and kills during enemy handover

Status: proposal, not implemented. It changes the network protocol and combat code and must be tested in game with 3+ players.

## Problems (verified in code, base 0.69.0 / 4759120)

All enemy messages (Control, Hit, Health, Handover) share the ordered `ReliableChannel.World` and are relayed by the host (`GameSession.Relay`). The host dispatches to itself before writing to the other targets, so a reply it sends while handling a message (for example `ForwardHit`) can reach a third PC before the original.

Terms: O = old owner, N = new owner, X = hitter, S = scene owner.

1. **Hits applied twice.** N queues or applies X's original hit (addressed to O), and O also forwards it (`EnemySync.Hits.cs` ~437-455, `ForwardHit` ~512). Variants: N is the scene owner, or the host is O and forwards before writing the original to N.
2. **Hits lost.**
   - When X == N, O drops the hit (`enemy.Controller != from.Id`), and O's next Health update overwrites N's local puppet damage.
   - When the host is O, a forward that reaches N before Control is dropped.
3. **Kill ignored.** O kills the enemy before it processes Control:
   - `OnHealth` accepts Died only from the current controller (`EnemySync.cs` ~2587).
   - `SetController` returns early for dead enemies, so no Handover is sent.
   - N takes control "sin traspaso" after 1 s, and the enemy is alive for everyone except O.
4. **Handover has no HP.** The comment at `EnemySync.cs` ~2448 says it does. `MakePuppet` runs before `SendHealth`, so O's last-frame damage is lost.
5. **Wrong attribution.** A forwarded hit is attributed to O, not to the real hitter.

## Design

1. **Hit identity.** Add trailing `ushort Origin` (the real hitter) and `uint Seq` to `EnemyFrame.Hit`.
   - `Seq` comes from a per-session counter on each PC that starts at 1; `0` means no deduplication.
   - Read these fields only when `Remaining >= 6`.
   - `ForwardHit` changes only `Controller`.
   - Use `Origin` for `LastHitter`/`RemoteSource`.
2. **Dedup window per enemy** (new pure type, unit-testable like `OwnershipEpoch`).
   - For each hitter, store the highest `Seq` seen and a 64-bit mask.
   - `TryMark(origin, seq)` runs at the top of `ApplyReadHit` for Hit/Extra/Parried.
   - `Merge` combines two windows.
3. **Handover carries state.** Add trailing fields `int Hp`, `byte Dead` and the dedup window to `Handover`.
   - In `TakeControl`, set `hp` from the handover and merge the window before `ApplyPendingHits`.
4. **Forwarding rules.**
   - A puppet that receives a hit addressed to itself queues it, even before it sees Control.
   - Remove the `enemy.Controller != from.Id` exclusion; the window prevents doubles.
   - When control moves away, forward the queued hits that were addressed to me.
5. **Kills.**
   - Died carries O's ownership epoch. `OnHealth` also accepts Died from the previous controller when the epoch is accepted.
   - `DieHere` clears `TakeDeadline` and the pending hits.
   - `UpdateTakeovers`/`TakeControl` skip dead enemies.
   - O sends a Handover with `Dead = 1` for an enemy that died before release.
6. **Optional: late Handover after a timeout.** Rebase HP using a short log of hits applied since the takeover.

Why each hit is applied exactly once: O applies a hit only while it is the controller, that is, before it handles Control. Its Handover then follows on the same FIFO channel and carries both that damage and that hit's id. N merges both before applying any hit as owner. If O did not apply the hit, O forwards it after the Handover, and N applies the first copy it sees. This holds for every placement of the host (O, N, S, X, or none of them).

Compatibility: bump `NetConstants.ProtocolVersion` (38 → 39). All new fields are trailing and read only when `Remaining` allows.
On the fork's 0.70.0 base the protocol is already the fork's own (1039) and stays so; its doc comment lists these combat changes.

## Tests

- **Unit tests in `tests/NetTests`:**
  - the dedup window (duplicate, out of order, too old, merge);
  - a simulator of O/N/S/X on a host-ordered bus that enumerates all orderings of {Control, hit, Handover, forward} for each host role, asserting each hit is applied once.
- **In game, 3–4 players, with a log line per applied `(origin, seq)`:**
  - fight while control swaps (host as O, as N, as hitter); logged damage must equal HP lost;
  - the new owner hits during the swap, and the damage is not lost;
  - the old owner kills exactly at the swap; the enemy stays dead everywhere, with no "sin traspaso";
  - N's HP right after the takeover equals O's last HP.

## Implementation notes (branch feat/enemy-exactly-once-hits)

- When control is taken without a handover HP (timeout, previous owner left), the new owner marks its own earlier hits as already counted (`MarkThrough`). This is correct only because a puppet's local HP already includes local hits; if an owner status update had overwritten that HP after such a hit, that damage is lost (same as before this change). Step 6 (rebasing on a late handover) would close this gap.
- A dead handover is neither sent nor accepted while the shared parry final is running, including the finishing blow after everyone parried, until the run closes (`InSharedFinalScene`): every PC runs the boss's own final scene there. On 0.70.0 the author's `InSharedFinal` no longer counts the finishing blow (`Succeeded`), so it is not used for this.
