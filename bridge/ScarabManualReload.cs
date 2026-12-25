using System.Numerics;

internal static unsafe partial class Program
{
    private readonly record struct ScarabReloadMount(uint Item, Vector3 Socket, int Capacity, int Loaded, int Reserve,
        bool MagazineOut = false, bool BoltOpen = false, Vector3? Bolt = null, bool Nova = false,
        DockShape? Shape = null, uint SlideAck = 0, uint SliderContact = 0, long SliderTick = -1,
        bool PropContact = false, long VisualTick = 0, float? VisualProgress = null, Vector3? PalmOffset = null);
    private readonly record struct ScarabReloadCommand(uint Item, uint Value);
    private readonly record struct ScarabBoltFingers(Vector3 Index, Vector3 Pinky, Vector3 Grip = default,
        Vector3 Tracked = default, Vector3 Axis = default);

    private readonly record struct DroppedMagazinePose(Vector3 Position, float Roll = 0);
    private readonly record struct InventoryProps(Pose? Grenade, Pose? Held, Pose? Dropped, uint DroppedItem, uint HeldItem);

    // The input poll can precede the render that actually shows the fingers
    // touching. Wait for a fresh draw from the same press and object. A late
    // acquisition always starts at zero, with no motion carried in.
    private struct VrPinchWindow
    {
        private const uint Touch = 1 | 4 | 16 | 32 | 128;
        private const uint Nearby = 64, Unavailable = 256;
        private long pressedAt, lastDraw;
        private uint owner;
        private Vector3 handAtPress;
        private bool near, validDraw;
        public bool Pending => owner != 0;

        public void Cancel(string reason, long now)
        {
            if (Pending)
                Console.WriteLine($"VR pinch missed tick={now} item={owner} reason={reason} near={near} valid={validDraw} elapsed={now - pressedAt}ms");
            this = default;
        }

        public bool Acquire(bool edge, uint item, long tick, uint flags, Vector3 hand, long now)
        {
            if (edge)
            {
                this = default;
                owner = item;
                pressedAt = now;
                handAtPress = hand;
            }
            if (!Pending || owner != item || now < pressedAt ||
                Vector3.DistanceSquared(hand, handAtPress) > .09f * .09f)
            {
                Cancel("context-or-hand-changed", now);
                return false;
            }
            if (now - pressedAt > (near ? 135 : 65))
            {
                Cancel(!validDraw ? "no-fresh-glove" : near ? "near-only" : "outside", now);
                return false;
            }
            // Re-reading a cached pose must not extend the window or turn
            // a missing sample into an overlap.
            if (tick <= 0 || tick < pressedAt - 55 || tick > now + 16 || now - tick > 55 ||
                tick <= lastDraw || (flags & Unavailable) != 0) return false;
            lastDraw = tick;
            validDraw = true;
            if ((flags & Touch) != 0)
            {
                string source = (flags & 1) != 0 ? "index" : (flags & 4) != 0 ? "thumb" :
                    (flags & 16) != 0 ? "straddle" : (flags & 32) != 0 ? "assisted" : "swept";
                Console.WriteLine($"VR pinch captured tick={now} item={item} via={source} delay={now - pressedAt}ms age={now - tick}ms");
                this = default;
                return true;
            }
            if ((flags & Nearby) != 0) near = true;
            else if (near) Cancel("withdrew", now);
            return false;
        }
    }

    private partial struct ScarabReload
    {
        public const uint Button = 0x4000;
        private enum Phase { Idle, Ejecting, Shoulder, InHand, Seating, Attached, Taking, Removed }
        private Vector3 pullOrigin, pullSocket, lastPropPosition;
        private bool handReleased;
        private long lastTrackedAt;
        private uint returnToken;
        private Phase phase;
        private PauseCarry resume;
        private Quaternion? releaseRotation;
        private uint item;
        private bool freshGrip, waitForRelease, manualTap, rawTap, heldWhenEjecting;
        private bool boltReady, boltHeld, boltUsesIndex, boltAwaitingAck;
        private VrPinchWindow pinchWindow;
        private bool fireNeedsRelease, heldAtStop, releaseOnLift;
        private long tapClearSince, lastTouchSample;
        private Vector3 tapOrigin;
        private Vector3 boltStartOffset, boltTracked, boltAxis;
        private long boltStarted;
        private bool opening;
        private long peakTick;
        private ScarabBoltFingers? returnedHand;
        private Vector3 returnedOffset;
        private long returnedTick;
        private ScarabGuide guide;
        private long lastHeldSample;
        private Vector3? closestContact;
        // A squeeze that started at the shoulder stays an inventory gesture on its way out.
        public bool ShoulderSqueeze { get; private set; }
        public bool Guiding => guide.Attached;
        public Pose? GuidedGrip => guide.VisualGrip;
        public Vector3? PalmOffset { get; private set; }
        public bool Sliding => boltHeld;
        // An acknowledgement can outlive the actual gesture. Never latch the glove to it.
        public bool PinchPose => boltHeld || heldAtStop;
        private long commandUntil, ejectedAt;
        private Vector3 ejectedFrom, ejectionSpeed;

        public bool OwnsGrip => HoldingMagazine || phase is Phase.Attached or Phase.Taking or Phase.Seating || waitForRelease || boltHeld || boltAwaitingAck || heldAtStop;
        public bool HoldingMagazine => phase is Phase.InHand or Phase.Removed || (phase == Phase.Ejecting && heldWhenEjecting);
        public ScarabReloadCommand Command { get; private set; }
        public Vector3? HeldMagazine { get; private set; }
        public uint HeldItem => HeldMagazine.HasValue ? item : 0;
        public uint DroppedItem { get; private set; }
        public float BoltProgress { get; private set; }
        public uint BoltGripItem => boltHeld || boltAwaitingAck || heldAtStop ? item : 0;

        // Keep ownership of the original tap pulse across weapon and context changes.
        public uint RouteButton(uint buttons, ScarabReloadMount? mount, bool canStart, long now,
            Vector3 socket = default, Vector3 weaponDown = default)
        {
            bool tapped = (buttons & Button) != 0;
            if (!tapped) manualTap = false;
            else if (!rawTap && mount is ScarabReloadMount sample)
            {
                manualTap = true;
                if (phase is Phase.Idle or Phase.Shoulder or Phase.InHand && canStart && !sample.MagazineOut && !boltHeld && !boltAwaitingAck && !heldAtStop)
                {
                    item = sample.Item;
                    heldWhenEjecting = phase == Phase.InHand;
                    phase = Phase.Ejecting;
                    freshGrip = false;
                    releaseRotation = null;
                    ejectedFrom = socket;
                    ejectionSpeed = weaponDown * 0.35f;
                    Request(1, now);
                }
            }
            rawTap = tapped;
            if (manualTap) buttons &= ~Button;
            const uint fire = 0x10000u;
            if ((buttons & fire) == 0) fireNeedsRelease = false;
            else if (phase == Phase.Ejecting || boltHeld || boltAwaitingAck || heldAtStop || mount is { BoltOpen: true } ||
                mount is { MagazineOut: true, Loaded: 0 }) fireNeedsRelease = true;
            if (fireNeedsRelease) buttons &= ~fire;
            return buttons;
        }

        private void Request(uint action, long now)
        {
            Command = new(item, ((uint)now << 3) | action);
            commandUntil = now + 600;
        }

        public DroppedMagazinePose? DroppedMagazine(long now)
        {
            if (ejectedAt == 0 || now < ejectedAt || now - ejectedAt >= 590) return null;
            float seconds = (now - ejectedAt) * 0.001f;
            var center = ejectedFrom + seconds * ejectionSpeed - (4.9f * seconds * seconds) * Vector3.UnitY;
            return new(center, 5f * seconds);
        }

        public void Update(ScarabReloadMount? mount, bool available, bool gripActive, bool squeezed,
            Vector3? left, Vector3 shoulder, Vector3? socket, long now, Quaternion? bodyHeading = null,
            Quaternion? wrist = null, Quaternion? weapon = null, bool allowPropGrab = false,
            bool renderable = true)
        {
            HeldMagazine = null;
            if (gripActive && !squeezed) ShoulderSqueeze = false;
            if (resume.Pending)
            {
                ResumeHand(mount, available, gripActive, squeezed, left, wrist, renderable, now);
                return;
            }
            if (resume.WaitForMenu(available && !mount.HasValue && Command == default &&
                phase is Phase.InHand or Phase.Removed, now)) return;
            if (gripActive && !squeezed) waitForRelease = false;
            if (!available || mount is not ScarabReloadMount sample)
            {
                ResetGrip(OwnsGrip && (squeezed || !gripActive));
                return;
            }
            if (item != sample.Item)
            {
                ResetGrip(OwnsGrip && squeezed);
                item = sample.Item;
            }
            // Only a fresh, unclaimed grip on the rendered prop can enter
            // Attached. Pulling it clear commits the same transaction as the
            // existing button. Merely resting the hand there changes nothing.
            bool handDown = gripActive && squeezed && left.HasValue;
            if (!gripActive) freshGrip = false;
            if (phase == Phase.Attached)
            {
                if (!handDown || !allowPropGrab || sample.MagazineOut || socket == null || sample.Nova)
                {
                    ResetGrip(squeezed || !gripActive);
                    item = sample.Item;
                    return;
                }
                Vector3 away = left.Value - pullOrigin;
                Vector3 relative = away - (socket.Value - pullSocket);
                if (away.LengthSquared() >= .032f * .032f && Vector3.Dot(away, relative) >= .025f * away.Length())
                {
                    phase = Phase.Taking;
                    handReleased = false;
                    lastTrackedAt = now;
                    lastPropPosition = left.Value;
                    Request(1, now);
                    Console.WriteLine($"VR inventory pull requested tick={now} item={item}");
                }
            }
            if (phase is Phase.Taking or Phase.Removed)
            {
                // Missing one pose isn't a grip release. An explicit lift always
                // wins, and loss of the scene or input context resets above.
                if (handDown && !handReleased)
                {
                    lastTrackedAt = now;
                    lastPropPosition = left.Value;
                }
                else if ((gripActive && !squeezed) || now < lastTrackedAt || now - lastTrackedAt > 95)
                    handReleased = true;
            }
            if (phase == Phase.Taking)
            {
                if (sample.MagazineOut)
                {
                    returnToken = (Command.Value & ~7u) | 5u;
                    Command = default;
                    lastHeldSample = now;
                    guide = default;
                    closestContact = null;
                    PalmOffset = sample.PalmOffset;
                    phase = Phase.Removed;
                    Console.WriteLine($"VR inventory prop detached tick={now} item={item} released={handReleased}");
                }
                else if (now >= commandUntil)
                {
                    ResetGrip(squeezed || !gripActive);
                    return;
                }
            }
            if (phase == Phase.Removed)
            {
                // Only the continuous grab owns this return token. Dropping
                // the prop leaves its existing reserve credit untouched.
                if (!sample.MagazineOut || handReleased)
                {
                    if (sample.MagazineOut)
                    {
                        ejectedAt = now;
                        releaseRotation = null;
                        ejectedFrom = lastPropPosition;
                        ejectionSpeed = default;
                        DroppedItem = item;
                    }
                    ResetGrip(squeezed || !gripActive);
                    freshGrip = gripActive && !squeezed;
                    return;
                }
                if (!handDown)
                {
                    HeldMagazine = lastPropPosition;
                    return;
                }
            }
            if (phase == Phase.Ejecting)
            {
                if (sample.MagazineOut)
                {
                    phase = heldWhenEjecting && squeezed ? Phase.InHand : Phase.Shoulder;
                    Command = default;
                    ejectedAt = now;
                    DroppedItem = item;
                    Console.WriteLine($"Manual reload magazine out. item={item} reserve={sample.Reserve}");
                }
                else if (now >= commandUntil)
                {
                    Command = default;
                    phase = heldWhenEjecting && squeezed ? Phase.InHand : Phase.Shoulder;
                }
            }
            if (phase == Phase.Seating && (!sample.MagazineOut || now >= commandUntil))
            {
                ResetGrip(squeezed);
                if (!sample.MagazineOut)
                    Console.WriteLine($"Manual reload magazine seated. item={item} loaded={sample.Loaded} reserve={sample.Reserve}");
            }
            bool atShoulder = left is Vector3 palm && InMagazineReach(palm, shoulder, bodyHeading);
            if (phase == Phase.Idle) phase = Phase.Shoulder;
            if (gripActive && !boltHeld && !boltAwaitingAck && !heldAtStop && (phase == Phase.Shoulder || phase == Phase.InHand || phase == Phase.Removed))
            {
                if (!squeezed)
                {
                    if (phase == Phase.InHand) EndGuide("released");
                    PalmOffset = null;
                    phase = Phase.Shoulder;
                    freshGrip = true;
                }
                else if (phase == Phase.Shoulder && freshGrip)
                {
                    freshGrip = false;
                    // The outer 3 cm only suppress a stray fist gesture. They never grant a pickup.
                    ShoulderSqueeze = atShoulder || (left is Vector3 edge &&
                        InMagazineReach(edge, shoulder, bodyHeading, margin: 0.03f));
                    if (!waitForRelease && allowPropGrab && !sample.Nova && !sample.MagazineOut && sample.PropContact &&
                        left is Vector3 current && socket is Vector3 attached && sample.VisualTick > 0 &&
                        sample.VisualTick <= now + 16 && now - sample.VisualTick <= 65)
                    {
                        phase = Phase.Attached;
                        pullOrigin = current;
                        pullSocket = attached;
                        Console.WriteLine($"VR inventory contact tick={now} item={item} draw={sample.VisualTick}");
                    }
                    else if (!waitForRelease && sample.Reserve > 0 && atShoulder)
                    {
                        phase = Phase.InHand;
                        PalmOffset = sample.PalmOffset;
                        guide = default;
                        lastHeldSample = now;
                        closestContact = null;
                        Vector3 offset = left.Value - shoulder;
                        Console.WriteLine($"Manual reload picked up spare magazine from left shoulder. item={item} " +
                            $"offset=({offset.X:F2}, {offset.Y:F2}, {offset.Z:F2}) m. {ShoulderSample(offset, bodyHeading, now)}");
                    }
                    else if (!atShoulder && left is Vector3 hand && Vector3.DistanceSquared(hand, shoulder) <= 0.09f)
                    {
                        Vector3 miss = hand - shoulder;
                        Console.WriteLine($"Manual reload missed the shoulder magazine by ({miss.X:F2}, {miss.Y:F2}, {miss.Z:F2}) m. " +
                            ShoulderSample(miss, bodyHeading, now));
                    }
                }
                else if ((phase == Phase.InHand || phase == Phase.Removed) && sample.MagazineOut && left is Vector3 held && socket is Vector3 dock &&
                    !atShoulder)
                {
                    // Compact legacy rigs use the fallback. Mesh profiles use the same guide.
                    if (!sample.Nova && wrist is Quaternion handRotation && weapon is Quaternion socketRotation)
                    {
                        if (sample.Shape is DockShape shape && shape.Item == item && shape.Tick >= lastHeldSample &&
                            (!closestContact.HasValue || shape.Center.LengthSquared() < closestContact.Value.LengthSquared()))
                            closestContact = shape.Center;
                        guide.Update(item, sample.Shape is { } live && live.Tick >= lastHeldSample ? live : null,
                            dock, socketRotation, held, handRotation, now, returning: phase == Phase.Removed, palmOffset: PalmOffset);
                    }
                    else guide = default;
                    if (sample.Nova ? Vector3.DistanceSquared(held, dock) <= 0.072f * 0.072f : guide.Stop)
                    {
                        if (phase == Phase.Removed)
                        {
                            if (returnToken != 0 && !sample.Nova)
                            {
                                Command = new(item, returnToken);
                                commandUntil = now + 600;
                                Console.WriteLine($"VR inventory return requested item={item} tick={now} token={returnToken}");
                                returnToken = 0;
                            }
                            else return;
                        }
                        else Request(2, now);
                        phase = Phase.Seating;
                        Console.WriteLine($"Manual reload requested magazine seating. item={item} guided={guide.Stop} tick={now}");
                    }
                }
                else if (phase == Phase.InHand || phase == Phase.Removed) guide = default;
            }
            if (!gripActive || left == null) guide = default;
            if ((HoldingMagazine || (phase == Phase.Seating && guide.Attached)) && left is Vector3 inHand)
                HeldMagazine = guide.VisualGrip is Pose guided ? ReloadPosition(guided) : inHand;
        }

        private void EndGuide(string reason)
        {
            if (closestContact is Vector3 closest)
                Console.WriteLine($"VR inventory socket {reason} item={item} closestRenderedOffset={closest} attached={guide.Attached} stop={guide.Stop}");
            guide = default;
            closestContact = null;
        }

        public void UpdateBolt(ScarabReloadMount? mount, ScarabBoltFingers? fingers, bool squeezed, long now)
        {
            if (!squeezed || fingers == null || mount?.Item != item)
            {
                heldAtStop = false;
                returnedHand = null;
            }
            // A single squeeze can contain several separate drags. Remember a
            // completed return even when it precedes the inventory response.
            if (heldAtStop && opening && returnedHand == null && fingers is ScarabBoltFingers returning &&
                mount is { Nova: false, Bolt: Vector3 anchor, BoltOpen: false, Loaded: > 0,
                           VisualProgress: <= .18f } draw && draw.VisualTick > peakTick &&
                draw.VisualTick <= now + 16 && now - draw.VisualTick <= 65 &&
                Vector3.Dot(returning.Tracked - boltTracked, boltAxis) < .018f)
            {
                returnedHand = returning;
                returnedOffset = returning.Grip - anchor;
                returnedTick = now;
            }
            if (boltAwaitingAck)
            {
                bool accepted = mount is ScarabReloadMount reply && reply.Item == item &&
                    (reply.SlideAck == Command.Value || (!opening && !reply.BoltOpen));
                if (!accepted && mount?.Item == item && now < commandUntil) return;
                Console.WriteLine($"Manual slider ack={accepted} item={item} tick={now} opening={opening}");
                boltAwaitingAck = false;
                if (!accepted) heldAtStop = false;
                BoltProgress = 0;
                Command = default;
            }
            if (heldAtStop)
            {
                if (returnedHand is not ScarabBoltFingers origin ||
                    mount is not { BoltOpen: false, Loaded: > 0, Bolt: not null } || now - returnedTick > 125)
                {
                    if (now - returnedTick > 125) returnedHand = null;
                    BoltProgress = mount is { BoltOpen: false } ? 1 : 0;
                    return;
                }
                // Keep the same grip owner across the turn, with a new drag origin.
                heldAtStop = false;
                boltHeld = true;
                boltStarted = returnedTick;
                boltStartOffset = returnedOffset;
                boltTracked = origin.Tracked;
                boltAxis = origin.Axis;
                returnedHand = null;
                BoltProgress = 0;
                Console.WriteLine($"VR slider returned item={item} tick={now} sample={returnedTick}");
            }
            if (mount is not { Bolt: Vector3 target } sample || sample.Item != item ||
                (sample.Nova && (!sample.BoltOpen || sample.MagazineOut || sample.Loaded == 0)) ||
                fingers is not ScarabBoltFingers hand || phase != Phase.Shoulder || waitForRelease ||
                (boltHeld && sample.BoltOpen == opening))
            {
                pinchWindow.Cancel(fingers == null ? "input-unavailable" : "context-changed", now);
                boltReady = boltHeld = releaseOnLift = false;
                tapClearSince = 0;
                BoltProgress = 0;
                return;
            }
            bool canConfirm = !sample.Nova && sample.BoltOpen && !sample.MagazineOut && sample.Loaded > 0;
            if (squeezed || !canConfirm || boltHeld || (sample.SliderContact & 256u) != 0) tapClearSince = 0;
            if (!squeezed)
            {
                pinchWindow.Cancel("released", now);
                bool confirm = canConfirm && boltHeld && releaseOnLift;
                releaseOnLift = false;
                if (canConfirm && !boltHeld && (sample.SliderContact & 256u) == 0)
                {
                    // Treat the palm as a virtual UI tap. Require clear space
                    // first, then a fresh contact and motion from this same hand.
                    if (now - lastTouchSample > 100) tapClearSince = 0;
                    lastTouchSample = now;
                    if ((sample.SliderContact & 8u) == 0)
                    {
                        if (tapClearSince == 0)
                        {
                            tapClearSince = now;
                            tapOrigin = hand.Tracked;
                        }
                    }
                    else
                    {
                        confirm = tapClearSince != 0 && now - tapClearSince >= 90 &&
                            Vector3.DistanceSquared(hand.Tracked, tapOrigin) >= .025f * .025f;
                        tapClearSince = 0;
                    }
                }
                if (confirm)
                {
                    opening = false;
                    boltReady = boltHeld = false;
                    boltAwaitingAck = true;
                    BoltProgress = 0;
                    Request(3, now);
                    Console.WriteLine($"VR slider confirmed on lift or palm touch tick={now} item={item}");
                    return;
                }
                boltReady = true;
                boltHeld = false;
                BoltProgress = 0;
                return;
            }
            if (!boltHeld)
            {
                if (!boltReady && (sample.Nova || !pinchWindow.Pending)) return;
                bool edge = boltReady;
                boltReady = false;
                if (sample.Nova)
                {
                    float indexGap = Vector3.DistanceSquared(hand.Index, target);
                    float pinkyGap = Vector3.DistanceSquared(hand.Pinky, target);
                    if (MathF.Min(indexGap, pinkyGap) > 0.047f * 0.047f) return;
                    boltUsesIndex = indexGap <= pinkyGap;
                }
                else
                {
                    if (!pinchWindow.Acquire(edge, sample.Item, sample.SliderTick == -1 ? now : sample.SliderTick,
                            sample.SliderContact, hand.Tracked, now)) return;
                    boltUsesIndex = (sample.SliderContact & 1u) != 0;
                }
                releaseOnLift = false;
                opening = !sample.BoltOpen;
                // Fingertips select the virtual control once. Do not count the
                // animated glove closing, or the other hand moving, as a drag.
                boltStartOffset = (sample.Nova ? (boltUsesIndex ? hand.Index : hand.Pinky) : hand.Grip) - target;
                boltAxis = hand.Axis;
                boltTracked = hand.Tracked;
                boltStarted = now;
                boltHeld = true;
                Console.WriteLine($"Manual slider contact tick={now} item={item} index={boltUsesIndex} opening={opening} mask={sample.SliderContact}");
                return;
            }
            Vector3 movement = (sample.Nova ? (boltUsesIndex ? hand.Index : hand.Pinky) : hand.Grip) - target - boltStartOffset;
            if (movement.X * movement.X + movement.Y * movement.Y > 0.07f * 0.07f)
            {
                boltHeld = false;
                BoltProgress = 0;
                return;
            }
            if (canConfirm)
            {
                // The panel is already at its stop. Qualify a deliberate
                // drag, then wait for a real trigger-up before committing it.
                if (now - boltStarted >= 45 && MathF.Abs(movement.Z) >= .018f &&
                    MathF.Abs(Vector3.Dot(hand.Tracked - boltTracked, boltAxis)) >= .018f)
                    releaseOnLift = true;
                BoltProgress = 0;
                return;
            }
            float direction = opening ? 1 : -1;
            float travel = movement.Z * direction;
            if (!sample.Nova)
                travel = MathF.Min(travel, Vector3.Dot(hand.Tracked - boltTracked, boltAxis) * direction);
            BoltProgress = Math.Clamp(travel / (sample.Nova ? 0.034f : 0.040f), 0f, 1f);
            // Visible progress is scaled with the avatar. Accept a complete
            // rendered drag with real input even at the smaller avatar sizes.
            if (!sample.Nova && sample.VisualProgress is >= .94f && travel >= .025f &&
                sample.VisualTick > boltStarted && sample.VisualTick <= now + 16 && now - sample.VisualTick <= 65)
                BoltProgress = 1f;
            if (BoltProgress < 1f || (!sample.Nova && now - boltStarted < 45)) return;
            peakTick = Math.Max(now, sample.VisualTick);
            returnedHand = null;
            boltHeld = false;
            if (sample.Nova) waitForRelease = true;
            else heldAtStop = true;
            // No inventory event when the game reports an empty slider.
            if (sample.Loaded == 0 || (!opening && sample.MagazineOut))
            {
                BoltProgress = 0;
                return;
            }
            boltAwaitingAck = true;
            Request(opening ? 4u : 3u, now);
            Console.WriteLine($"Manual slider gesture tick={now} item={item} duration={now - boltStarted}ms " +
                $"opening={opening} travel={travel:F3} command={Command.Value}");
        }

        public void ResetGrip(bool wait)
        {
            EndGuide("reset");
            resume = default;
            phase = Phase.Idle;
            ShoulderSqueeze = false;
            freshGrip = false;
            heldWhenEjecting = handReleased = false;
            returnToken = 0;
            lastTrackedAt = 0;
            PalmOffset = null;
            pinchWindow = default;
            returnedHand = null;
            peakTick = returnedTick = 0;
            boltReady = boltHeld = boltAwaitingAck = heldAtStop = releaseOnLift = false;
            lastTouchSample = tapClearSince = 0;
            BoltProgress = 0;
            waitForRelease |= wait;
            Command = default;
            HeldMagazine = null;
        }
    }

    private static Vector3 ReloadPosition(Pose pose) => new(pose.X, pose.Y, pose.Z);

    private static readonly Quaternion MagazineInGrip =
        Quaternion.CreateFromAxisAngle(Vector3.UnitX, -80f * MathF.PI / 180);

    private struct ShoulderReference
    {
        private Vector3? uprightEyes;

        public Vector3 Eyes(Pose head)
        {
            Vector3 position = ReloadPosition(head);
            var q = new Quaternion(head.Qx, head.Qy, head.Qz, head.Qw);
            Vector3 forward = Vector3.Transform(-Vector3.UnitZ, q);
            if (uprightEyes is not Vector3 reference ||
                new Vector2(position.X - reference.X, position.Z - reference.Z).LengthSquared() > 0.32f * 0.32f)
                uprightEyes = position;
            else if (forward.Y >= -0.34f)
                uprightEyes = Vector3.Lerp(reference, position, 0.12f);
            return uprightEyes.Value;
        }
    }

    private static Vector3 LevelInventoryRight(Quaternion heading)
    {
        var right = Vector3.Transform(Vector3.UnitX, heading);
        right.Y = 0;
        return right.LengthSquared() >= 0.25f ? Vector3.Normalize(right) : Vector3.UnitX;
    }

    private static bool InMagazineReach(Vector3 palm, Vector3 shoulder, Quaternion? bodyHeading, float margin = 0)
    {
        // The same 40 cm disk follows the body as the player turns.
        Vector3 local = ShoulderOffset(palm - shoulder, bodyHeading);
        if (local.Z > 0.17f + margin || local.Z < -0.21f - margin) return false;
        float radius = 0.20f + margin;
        return local.X * local.X + local.Y * local.Y <= radius * radius;
    }

    private static Vector3 ShoulderOffset(Vector3 delta, Quaternion? heading)
    {
        Vector3 right = LevelInventoryRight(heading ?? Quaternion.Identity);
        Vector3 forward = Vector3.Cross(Vector3.UnitY, right);
        return new(Vector3.Dot(delta, right), delta.Y, Vector3.Dot(delta, forward));
    }

    private static string ShoulderSample(Vector3 delta, Quaternion? heading, long now)
    {
        Vector3 mm = ShoulderOffset(delta, heading) * 1000f;
        return FormattableString.Invariant($"tick={now} rightMm={mm.X:F0} upMm={mm.Y:F0} forwardMm={mm.Z:F0}");
    }

    private static Vector3 ShoulderMagazinePosition(Vector3 eyeAnchor, Quaternion heading, VrFitProfile fit)
    {
        Vector3 right = LevelInventoryRight(heading);
        Vector3 forward = Vector3.Cross(Vector3.UnitY, right);
        float scale = (fit?.CharacterSize ?? 100) * 0.01f;
        // Move the previous target 7 cm toward the head centerline at every avatar scale.
        // Apply the measured shift in tracking space, preserving the avatar's height and scale adjustment.
        return eyeAnchor - right * (scale * 0.16f + 0.05f) - forward * 0.05f;
    }

    private static (Vector3 Position, Quaternion Rotation) HoldMagazineInPalm(Vector3 palm, Quaternion grip, bool nova = false, Vector3? palmOffset = null)
    {
        var palmPitch = Quaternion.CreateFromAxisAngle(Vector3.UnitX, 10 * MathF.PI / 180);
        Quaternion palmFrame = Quaternion.Normalize(grip * palmPitch);
        // Freeze the rendered glove's local fit at pickup. The same transform
        // is used during both free movement and contact. Legacy rigs fall back.
        Vector3 local = !nova && palmOffset is Vector3 fit ? fit :
            new Vector3(nova ? 0.040f : 0.048f, 0.012f, -0.015f);
        Vector3 offset = Vector3.Transform(local, palmFrame);
        return (palm + offset, Quaternion.Normalize(grip * MagazineInGrip));
    }

    private static uint WriteInventoryTransforms(GameProjection projection, Pose head, InventoryProps props, float[] transforms)
    {
        uint Place(Pose? prop, int slot) => prop is Pose pose &&
            projection.TryRifleTransform(head, pose, transforms.AsSpan(slot * 12, 12)) ? 1u << slot : 0;
        return Place(props.Grenade, 1) | Place(props.Held, 2) | Place(props.Dropped, 3);
    }

    private static void VerifyScarabManualReload()
    {
        const uint reload = ScarabReload.Button;
        var mount = new ScarabReloadMount(17, Vector3.UnitZ, 40, 25, 80);
        var empty = mount with { Loaded = 0, Reserve = 105, MagazineOut = true };
        var filled = mount with { Loaded = 40, Reserve = 65 };
        ShoulderReference anchor = default;
        Pose eyes = new() { Qw = 1 };
        Vector3 upright = anchor.Eyes(eyes);
        var leaned = Quaternion.CreateFromAxisAngle(Vector3.UnitX, -0.85f);
        if (anchor.Eyes(new Pose { Y = -0.14f, Z = -0.08f, Qx = leaned.X, Qw = leaned.W }) != upright)
            throw new InvalidOperationException("Looking down must leave the shoulder magazine in place.");
        var seatedFit = new VrFitProfile(Seated: true);
        Vector3 shoulder = ShoulderMagazinePosition(upright, Quaternion.Identity, seatedFit);
        Vector3 grenade = CampaignLeftGrip.GrenadePosition(eyes, Quaternion.Identity, seatedFit);
        Vector3 socket = new(0.18f, -0.35f, -0.41f);
        Quaternion heading = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.75f);
        Vector3 rotatedShoulder = ShoulderMagazinePosition(upright, heading, seatedFit);
        if (shoulder.Z <= 0 || Vector3.DistanceSquared(rotatedShoulder, Vector3.Transform(shoulder, heading)) > 0.000001f ||
            !InMagazineReach(shoulder + new Vector3(-0.06f, 0.09f, 0.06f), shoulder, Quaternion.Identity) ||
            InMagazineReach(upright, shoulder, Quaternion.Identity) ||
            InMagazineReach(grenade, shoulder, Quaternion.Identity) || InMagazineReach(socket, shoulder, Quaternion.Identity))
            throw new InvalidOperationException("The shoulder pickup must stay clear of the face center, waist and other interactions.");
        Vector3 oldShoulder = shoulder - 0.16f * Vector3.UnitY;
        if (!InMagazineReach(oldShoulder + new Vector3(0.07f, 0.16f, 0.02f), shoulder, Quaternion.Identity) ||
            !InMagazineReach(oldShoulder + new Vector3(-0.07f, 0.24f, -0.05f), shoulder, Quaternion.Identity) ||
            !InMagazineReach(shoulder + new Vector3(-0.17f, 0.05f, 0.04f), shoulder, Quaternion.Identity))
            throw new InvalidOperationException("The raised and widened target must cover the recorded shoulder reaches.");
        VerifyShoulderGestures(eyes, shoulder, empty);
        Pose atTempleEdge = new() { X = -0.17f, Y = -0.04f, Z = 0.00f, Qw = 1 };
        Vector3 templePoint = ReloadPosition(atTempleEdge);
        bool templeGesture = CampaignLeftGrip.IsAtTemple(eyes, atTempleEdge);
        if (!templeGesture || !InMagazineReach(templePoint, shoulder, Quaternion.Identity))
            throw new InvalidOperationException("The test hand must be in both the temple zone and the larger shoulder target.");
        ScarabReload overlap = default;
        overlap.Update(empty, true, true, false, templePoint, shoulder, socket, 1);
        if (overlap.OwnsGrip || overlap.HeldMagazine.HasValue)
            throw new InvalidOperationException("Proximity alone must not pick up a shoulder prop.");
        CampaignVisionTrigger vision = default;
        if (vision.Update(new ButtonState { Active = 1 }, eyes, atTempleEdge, true, 10) != 0 ||
            vision.Update(new ButtonState { Active = 1, Pressed = 1 }, eyes, atTempleEdge, true, 40) != CampaignVisionTrigger.Nanovision)
            throw new InvalidOperationException("The left trigger must still activate vision in the overlapping area.");
        overlap.Update(empty, true, true, false, templePoint, shoulder, socket, 40);
        if (overlap.OwnsGrip || overlap.ShoulderSqueeze)
            throw new InvalidOperationException("A trigger press without a grip claimed the pickup.");
        overlap.Update(empty, true, true, true, templePoint, shoulder, socket, 70);
        if (!overlap.OwnsGrip || !overlap.HeldMagazine.HasValue)
            throw new InvalidOperationException("Left Grip must remain available behind the ear.");
        for (int i = 0; i < 16; ++i)
        {
            float angle = i * MathF.PI / 8;
            Vector3 radial = LevelInventoryRight(heading) * MathF.Cos(angle) + Vector3.UnitY * MathF.Sin(angle);
            foreach (float depth in new[] { -.169f, -.11f, 0, .16f, .209f })
            {
                Vector3 center = rotatedShoulder + Vector3.Transform(Vector3.UnitZ * depth, heading);
                if (!InMagazineReach(center + radial * .199f, rotatedShoulder, heading) ||
                    InMagazineReach(center + radial * .201f, rotatedShoulder, heading))
                    throw new InvalidOperationException("The complete 40 cm pickup disk must follow body yaw.");
            }
        }
        Console.WriteLine("40 cm pickup disk, temple overlap and separate trigger and grip checks passed.");
        if (Vector3.DistanceSquared(grenade, new Vector3(-0.27f, -0.54f, -0.03f)) > 0.000001f ||
            Vector3.DistanceSquared(CampaignLeftGrip.GrenadePosition(eyes, heading, seatedFit),
                Vector3.Transform(grenade, heading)) > 0.000001f)
            throw new InvalidOperationException("The grenade model must use the center of the published waist reach.");
        CampaignLeftGrip grenadeGrip = default;
        Vector3 edge = grenade + new Vector3(-0.10f, 0.08f, -0.15f);
        Pose atGrenade = new() { X = edge.X, Y = edge.Y, Z = edge.Z, Qw = 1 };
        ButtonState released = new() { Active = 1 };
        ButtonState squeezed = new() { Active = 1, Pressed = 1 };
        grenadeGrip.Update(released, eyes, atGrenade, true, false, 10, fit: seatedFit);
        grenadeGrip.Update(squeezed, eyes, atGrenade, true, false, 20, fit: seatedFit);
        if (!grenadeGrip.HoldingGrenade || !grenadeGrip.ConsumesGrip)
            throw new InvalidOperationException("A reach near the edge of the published grenade area must still grab it.");
        grenadeGrip.Update(released, eyes, atGrenade, true, false, 30, fit: seatedFit);
        if (grenadeGrip.HoldingGrenade || grenadeGrip.Buttons(30) != CampaignLeftGrip.ThrowGrenade)
            throw new InvalidOperationException("Releasing the belt grenade must send one throw input.");
        var heldPose = HoldMagazineInPalm(Vector3.Zero, Quaternion.Identity);
        if (heldPose.Position.X <= 0 || Vector3.Dot(Vector3.Transform(Vector3.UnitY, heldPose.Rotation), -Vector3.UnitZ) < 0.95f)
            throw new InvalidOperationException("The magazine must stand along the palm from the little finger to the thumb.");
        ScarabReload state = default;
        if (state.RouteButton(reload, null, true, 10) != reload || state.OwnsGrip)
            throw new InvalidOperationException("The standard Reload button did not pass through.");
        state.RouteButton(0, null, true, 15);
        if (state.RouteButton(reload | 0x10000u, mount, true, 20, socket, -Vector3.UnitY) != 0 ||
            state.Command.Item != mount.Item || (state.Command.Value & 7) != 1)
            throw new InvalidOperationException("The tap must request one ejection for the current rifle.");
        state.Update(empty, true, true, true, shoulder, shoulder, socket, 25);
        if (state.Command != default || state.OwnsGrip ||
            state.HeldMagazine.HasValue ||
            state.DroppedMagazine(25) != new DroppedMagazinePose(socket) ||
            state.DroppedMagazine(125)?.Position.Y >= socket.Y || state.DroppedMagazine(615) != null)
            throw new InvalidOperationException("Ejection must show the old magazine dropping and leave the hand empty.");
        state.RouteButton(0, empty, true, 130);
        if (state.RouteButton(reload | 0x10000u, empty, true, 240) != 0 || state.Command != default)
            throw new InvalidOperationException("A second tap or trigger press cannot fill an empty magazine well.");
        state.Update(null, false, true, false, shoulder, shoulder, socket, 250);
        state.Update(empty, true, true, false, shoulder, shoulder, socket, 260);
        if (state.Command != default || state.HeldMagazine.HasValue)
            throw new InvalidOperationException("Switching back must leave the magazine out.");
        state.Update(empty, true, true, true, grenade, shoulder, socket, 270);
        state.Update(empty, true, true, true, shoulder, shoulder, socket, 280);
        if (state.HeldMagazine.HasValue || state.OwnsGrip)
            throw new InvalidOperationException("A hip grip must not pick up the magazine.");
        state.Update(empty, true, true, false, shoulder, shoulder, socket, 290);
        state.Update(empty, true, true, true, shoulder, shoulder, socket, 300);
        if (!state.HoldingMagazine || state.HeldMagazine != shoulder)
            throw new InvalidOperationException("A successful shoulder grab must place the magazine in the hand.");
        state.Update(empty, true, true, true, shoulder, shoulder, null, 305);
        if (!state.HoldingMagazine || state.Command != default)
            throw new InvalidOperationException("A rifle tracking gap must leave the spare in hand.");
        state.Update(empty, true, true, true, socket, shoulder, socket, 310);
        if (state.Command != default) throw new InvalidOperationException("A bare controller cannot dock a SCARAB prop.");
        var half = new Vector3(.018f, .090f, .057f);
        var contact = new DockShape(mount.Item, 320, half, new(.025f,-.135f,.008f), Quaternion.Identity);
        VerifyScarabGuide(contact);
        Quaternion palmQ = Quaternion.Conjugate(MagazineInGrip);
        var entry = socket + contact.Center - HoldMagazineInPalm(Vector3.Zero, palmQ).Position;
        state.Update(empty with { Shape = contact }, true, true, true, entry, shoulder, socket,
            320, wrist: palmQ, weapon: Quaternion.Identity);
        if (!state.Guiding || state.Command != default)
            throw new InvalidOperationException("First overlap must capture without completing a gesture.");
        var stop = contact with { Center = Vector3.Zero, Tick = 418 };
        state.Update(empty with { Shape = stop }, true, true, true, entry + Vector3.UnitY * .11f, shoulder, socket,
            418, wrist: palmQ, weapon: Quaternion.Identity);
        if (state.Command.Item != mount.Item || (state.Command.Value & 7) != 2)
            throw new InvalidOperationException("Seating must request one fill from the game reserve.");
        state.Update(filled, true, true, true, socket, shoulder, socket, 430);
        if (!state.OwnsGrip || state.Command != default)
            throw new InvalidOperationException("The seating request repeated or let the held grip escape.");
        state.Update(empty with { Reserve = 0 }, true, true, false, shoulder, shoulder, socket, 440);
        state.Update(empty with { Reserve = 0 }, true, true, true, shoulder, shoulder, socket, 445);
        if (state.OwnsGrip || state.HeldMagazine.HasValue)
            throw new InvalidOperationException("Grabbing at the shoulder with no reserve must leave the hand empty.");
        var finalSpare = mount with { Reserve = 9 };
        state.Update(finalSpare, true, true, false, shoulder, shoulder, socket, 450);
        state.Update(finalSpare, true, true, true, shoulder, shoulder, socket, 460);
        if (!state.HoldingMagazine || state.HeldMagazine != shoulder)
            throw new InvalidOperationException("The last spare must still be available to pick up.");
        state.RouteButton(reload, finalSpare, true, 470, socket, -Vector3.UnitY);
        state.Update(finalSpare with { Loaded = 0, Reserve = 34, MagazineOut = true }, true, true, true, shoulder, shoulder, socket, 475);
        if (!state.HoldingMagazine || state.HeldMagazine != shoulder)
            throw new InvalidOperationException("Ejecting must preserve the spare already in hand.");
        VerifyScarabBoltRelease(mount);
        VerifyVrPinchWindow(mount);
        VerifyScarabSlider(mount);
        VerifyRepeatedVrDrag(mount);
        VerifyInventoryPull(mount);
        VerifyPauseCarry(mount);
        VerifyScarabBoltRelease(mount with { Item = 21, Capacity = 20, Reserve = 120, Nova = true });
        Console.WriteLine("SCARAB ejection, left-shoulder pickup, magazine seating and the published grenade grab passed.");
    }

    private static void VerifyScarabGuide(DockShape contact)
    {
        // Alternating samples from a faster controller and a delayed draw.
        foreach (int lag in new[]{16,80}){
            var guideTest = new ScarabGuide();
            var q = Quaternion.Conjugate(MagazineInGrip);
            var outside = contact with {Center=new Vector3(0,-0.3f,0), Tick=100};
            var hand = new Vector3(0,-0.3f,0);
            guideTest.Update(contact.Item,outside,Vector3.Zero,Quaternion.Identity,hand,q,100);
            hand.Y += .005f;
            guideTest.Update(contact.Item,outside with {Tick=116},Vector3.Zero,Quaternion.Identity,hand,q,116);
            guideTest.Update(contact.Item,contact with {Tick=116+lag},Vector3.Zero,Quaternion.Identity,hand,q,116+lag);
            if(guideTest.Attached != (lag==16))throw new InvalidOperationException("Delayed magazine contact mismatch.");
        }
        var sideways = contact with { Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 1.58f) };
        var passing = contact with { Center = new(.13f,-.12f,0) };
        var start = contact with { Center = new(0,-.25f,0) };
        var end = contact with { Center = Vector3.Zero, Tick = contact.Tick + 15 };
        if (!contact.TouchesMouth(null) || sideways.TouchesMouth(null) || passing.TouchesMouth(null) ||
            !end.TouchesMouth(start) || end.TouchesMouth(start with { Tick = 1 }) || contact.AtStop() || !end.AtStop())
            throw new InvalidOperationException("Socket shape, sweep or stop failed.");
        foreach (float roll in new[] { 0f, .7f, -1.4f })
        {
            ScarabGuide guide = default;
            Quaternion frame = Quaternion.CreateFromYawPitchRoll(.35f, -.2f, roll);
            Quaternion wrist = frame * Quaternion.Conjugate(MagazineInGrip);
            Vector3 axis = Vector3.Transform(Vector3.UnitY, frame);
            Vector3 target = new(.15f, .23f, -.4f);
            Vector3 initial = target + Vector3.Transform(contact.Center, frame) - HoldMagazineInPalm(default, wrist).Position;
            ScarabGuide descending = default;
            descending.Update(contact.Item, end with { Tick = 310 }, target, frame, initial + axis * .135f, wrist, 310);
            descending.Update(contact.Item, contact, target, frame, initial, wrist, 320);
            if (descending.Attached) throw new InvalidOperationException("A descending pass caught on the guide.");
            guide.Update(contact.Item + 1, contact, target, frame, initial, wrist, 320);
            if (guide.Attached) throw new InvalidOperationException("Unrelated virtual item captured.");
            guide.Update(contact.Item, contact, target, frame, initial, wrist, 320);
            guide.Update(contact.Item, end, target, frame, initial, wrist, 398);
            if (!guide.Attached || guide.Stop) throw new InvalidOperationException("A stationary hand completed a gesture.");
            guide.Update(contact.Item, contact with { Tick = 410 }, target, frame, initial + .105f * axis, wrist, 410);
            if (guide.Stop) throw new InvalidOperationException("The rendered object is not seated yet.");
            guide.Update(contact.Item, end with { Tick = 426 }, target, frame, initial + .105f * axis, wrist, 426);
            if (!guide.Stop || guide.VisualGrip is not Pose grip ||
                Vector3.Distance(HoldMagazineInPalm(ReloadPosition(grip), wrist).Position, target) > .0002f)
                throw new InvalidOperationException("The wrist and prop must stay attached during alignment.");
            guide.Update(contact.Item, end with { Tick = 432 }, target, frame, initial - .1f * axis, wrist, 432);
            if (guide.Attached) throw new InvalidOperationException("Reversing out should free the guide.");
        }
        Console.WriteLine("SCARAB paired shape, swept overlap, off-axis rejection, rotated alignment and withdrawal passed.");
    }

    private static void VerifyVrPinchWindow(ScarabReloadMount mount)
    {
        var clear = mount with { Bolt = new Vector3(.02f,.06f,-.10f), SliderContact = 0 };
        var fingers = new ScarabBoltFingers(default, default, default, default, Vector3.UnitZ);
        ScarabReload Begin()
        {
            ScarabReload state = default;
            state.Update(clear, true, true, false, null, default, null, 900);
            state.UpdateBolt(clear, fingers, false, 970);
            return state;
        }

        foreach (uint flag in new uint[] {1, 4, 16, 32, 128 | 64})
        {
            ScarabReload test = Begin();
            test.UpdateBolt(clear with { SliderTick = 985 }, fingers, true, 1000);
            if (test.PinchPose || test.OwnsGrip) throw new InvalidOperationException("Press captured clear space.");
            var touch = clear with { SliderTick = 1010, SliderContact = flag };
            test.UpdateBolt(touch, fingers, true, 1016);
            if (!test.PinchPose || !test.OwnsGrip || test.BoltProgress != 0 || test.Command != default)
                throw new InvalidOperationException("Late draw failed to capture at zero travel.");
            test.UpdateBolt(touch, fingers, false, 1022);
            if (test.PinchPose || test.OwnsGrip) throw new InvalidOperationException("Release did not clear capture.");
        }

        ScarabReload delayed = Begin();
        delayed.UpdateBolt(clear with { SliderTick = 995, SliderContact = 64 }, fingers, true, 1000);
        delayed.UpdateBolt(clear with { SliderTick = 1008, SliderContact = 256 }, fingers, true, 1010);
        delayed.UpdateBolt(clear with { SliderTick = 1100, SliderContact = 4 }, fingers, true, 1105);
        if (!delayed.PinchPose || delayed.Command != default)
            throw new InvalidOperationException("Nearby pinch did not survive a missed draw.");

        foreach (string loss in new[] { "timeout", "tracking", "stale", "withdrawal", "same-draw", "release", "different-item", "distant" })
        {
            ScarabReload test = Begin();
            test.UpdateBolt(clear with { SliderTick = 995, SliderContact = 64 }, fingers, true, 1000);
            ScarabReloadMount next = clear with { SliderTick = 1070, SliderContact = 1 };
            if (loss == "tracking") test.UpdateBolt(clear, null, true, 1010);
            if (loss == "withdrawal") test.UpdateBolt(clear with { SliderTick = 1010 }, fingers, true, 1012);
            if (loss == "stale") next = next with { SliderTick = 980 };
            if (loss == "same-draw") next = next with { SliderTick = 995 };
            if (loss == "different-item") next = next with { Item = mount.Item + 1 };
            if (loss == "timeout") next = next with { SliderTick = 1160 };
            var pose = loss == "distant" ? fingers with { Tracked = Vector3.UnitX } : fingers;
            test.UpdateBolt(next, pose, loss != "release", loss == "timeout" ? 1161 : 1071);
            if (test.PinchPose || test.OwnsGrip || test.Command != default)
                throw new InvalidOperationException($"Unexpected pinch after {loss}.");
        }
        Console.WriteLine("VR pinch timing, input ownership, withdrawal and stale draw checks passed.");
    }

    private static void VerifyRepeatedVrDrag(ScarabReloadMount mount)
    {
        var home = new ScarabBoltFingers(default, default, default, default, Vector3.UnitZ);
        Vector3 motion = Vector3.UnitZ * .036f;
        var end = home with { Grip = motion, Tracked = motion };
        var sample = mount with { Bolt = Vector3.Zero, Loaded = 4, SliderContact = 1 };
        ScarabReload state = default;
        state.Update(sample, true, true, false, default, default, default, 10);
        state.UpdateBolt(sample, home, false, 10);
        state.UpdateBolt(sample, home, true, 20);
        uint previous = 0;
        for (int i = 0; i < 4; i++)
        {
            long t = 95 + 210 * i;
            var high = sample with { VisualTick = t, VisualProgress = 1f };
            state.UpdateBolt(high, home, true, t - 5);
            if (state.Command != default) throw new InvalidOperationException("Passive animation counted.");
            state.UpdateBolt(high, end, true, t);
            var request = state.Command;
            if ((request.Value & 7) != 4 || request.Value == previous || !state.PinchPose)
                throw new InvalidOperationException("A completed repeat drag was missed.");
            previous = request.Value;
            state.UpdateBolt(high, end, true, t + 12);
            if (request != state.Command) throw new InvalidOperationException("A held endpoint duplicated a request.");
            // The second pass returns before the game publishes its response.
            if (i == 1) state.UpdateBolt(high with { VisualTick = t + 43, VisualProgress = .02f }, home, true, t + 44);
            sample = sample with { SlideAck = previous, Loaded = 3-i, BoltOpen = i == 3 };
            state.UpdateBolt(sample with { VisualTick = t + 48, VisualProgress = i == 1 ? 0 : 1 },
                i == 1 ? home : end, true, t + 50);
            if (!state.PinchPose || state.Command != default)
                throw new InvalidOperationException("Acknowledgement lost the grab.");
            if (i != 1)
            {
                state.UpdateBolt(sample with { VisualTick = t, VisualProgress = 0f }, home, true, t + 55);
                state.UpdateBolt(sample with { VisualTick = t + 69, VisualProgress = .44f }, home, true, t + 70);
                if (state.Sliding) throw new InvalidOperationException("Stale or incomplete return rearmed a drag.");
            }
            state.UpdateBolt(sample with { VisualTick = t + 99, VisualProgress = 0f }, home, true, t + 100);
            if (state.Sliding != (i < 3)) throw new InvalidOperationException("Bad repeat threshold at zero.");
        }
        state.UpdateBolt(sample with { VisualTick = 930, VisualProgress = 1f }, end, true, 935);
        if (state.Command != default) throw new InvalidOperationException("Empty gesture repeated.");
        state.UpdateBolt(sample, null, false, 955);
        if (state.PinchPose || state.OwnsGrip) throw new InvalidOperationException("Tracking loss retained ownership.");
        Console.WriteLine("VR held pinch: four counted drags, delayed ack, stale returns, end jitter and empty stop passed.");
    }

    private static void VerifyInventoryPull(ScarabReloadMount mount)
    {
        var prop = mount with { PropContact = true, VisualTick = 100, Loaded = 0, Reserve = 0, BoltOpen = true };
        var away = -Vector3.UnitY * .055f;
        void Step(ref ScarabReload r, ScarabReloadMount sample, long tick, bool down,
            Vector3 hand = default, bool enabled = true, Vector3 anchor = default) =>
            r.Update(sample, true, true, down, hand, Vector3.One, anchor, tick, allowPropGrab: enabled);
        foreach (var ignored in new[] { prop with { PropContact = false }, prop with { VisualTick = 20 },
            prop with { Nova = true }, prop with { MagazineOut = true }, prop with { VisualTick = 150 } })
        {
            ScarabReload blocked = default;
            Step(ref blocked, ignored, 99, false);
            Step(ref blocked, ignored, 105, true);
            Step(ref blocked, prop, 118, true, away);
            if (blocked.OwnsGrip || blocked.Command != default)
                throw new InvalidOperationException("Invalid or late surface stole a grip.");
        }
        ScarabReload guard = default;
        Step(ref guard, prop, 98, false);
        Step(ref guard, prop, 105, true, enabled: false);
        if (guard.OwnsGrip) throw new InvalidOperationException("Another interaction lost grip ownership.");
        Step(ref guard, prop, 110, false);
        Step(ref guard, prop, 115, true);
        Step(ref guard, prop, 120, true, away, anchor: away);
        Step(ref guard, prop, 130, false);
        if (guard.Command != default || guard.OwnsGrip) throw new InvalidOperationException("Movement together caused removal.");
        foreach (bool earlyRelease in new[] { false, true })
        {
            ScarabReload r = default;
            Step(ref r, prop, 98, false);
            Step(ref r, prop, 105, true);
            if (!r.OwnsGrip || r.HoldingMagazine || r.Command != default)
                throw new InvalidOperationException("Contact must reserve the grip without removing the prop.");
            Step(ref r, prop, 155, true, away);
            var token = r.Command;
            if ((token.Value & 7) != 1 || !r.OwnsGrip || r.HeldMagazine != null)
                throw new InvalidOperationException("Removal was not pending.");
            Step(ref r, prop, 160, !earlyRelease, away);
            r.Update(prop, true, false, false, null, Vector3.One, default, 170);
            if (r.Command != token) throw new InvalidOperationException("Duplicate removal command.");
            var empty = prop with { MagazineOut = true, PropContact = false, Reserve = 30 };
            Step(ref r, empty, 180, !earlyRelease, away);
            if (r.Command != default || r.HoldingMagazine == earlyRelease || r.DroppedMagazine(180).HasValue != earlyRelease)
                throw new InvalidOperationException("Detached prop was lost or drawn twice.");
            if (!earlyRelease)
            {
                r.Update(empty, true, false, false, null, Vector3.One, default, 192);
                if (r.HeldMagazine != away || !r.OwnsGrip || r.DroppedMagazine(192).HasValue)
                    throw new InvalidOperationException("One missing pose dropped the held prop.");
                Step(ref r, empty, 210, true, Vector3.Zero);
                if (r.Guiding || r.Command != default || r.HeldMagazine != Vector3.Zero)
                    throw new InvalidOperationException("Removed prop became a fresh spare.");
                Step(ref r, empty, 240, false);
            }
            if (r.HeldMagazine.HasValue || !r.DroppedMagazine(246).HasValue || r.OwnsGrip)
                throw new InvalidOperationException("Detached prop release failed.");
            Step(ref r, empty, 250, true, Vector3.One);
            if (!r.HoldingMagazine) throw new InvalidOperationException("New pickup not available after release.");
        }
        foreach (int units in new[] { 0, 13, 40 })
        {
            ScarabReload same = default;
            var initial = prop with { Loaded = units, Reserve = 0, BoltOpen = units == 0 };
            Step(ref same, initial, 98, false);
            Step(ref same, initial, 105, true);
            Step(ref same, initial, 155, true, away);
            uint receipt = same.Command.Value;
            var detached = initial with { MagazineOut = true, PropContact = false,
                Loaded = units == 0 ? 0 : 1, Reserve = Math.Max(0, units-1) };
            var rot = Quaternion.Conjugate(MagazineInGrip);
            var half = new Vector3(.018f, .090f, .057f);
            void Draw(long t, float y)
            {
                var center = new Vector3(0, y, 0);
                var shape = new DockShape(prop.Item, t - 5, half, center, Quaternion.Identity);
                same.Update(detached with { Shape = shape }, true, true, true,
                    center - HoldMagazineInPalm(default, rot).Position, Vector3.One, Vector3.Zero, t,
                    wrist: rot, weapon: Quaternion.Identity);
            }
            Draw(175, 0);
            if (units == 13)
            {
                same.PauseHand(true);
                Draw(184, 0);
            }
            Draw(190, -.018f);
            Draw(220, -.120f);
            Draw(260, -.145f);
            if (same.Guiding || same.Command != default || !same.HoldingMagazine)
                throw new InvalidOperationException("An outward pull caused an immediate return.");
            Draw(286, -.110f);
            if (!same.Guiding || same.Command != default)
                throw new InvalidOperationException("Re-entry didn't capture the held prop.");
            Draw(392, 0);
            if (same.Command.Item != prop.Item || same.Command.Value != ((receipt & ~7u) | 5u))
                throw new InvalidOperationException("A returning prop lost its original receipt.");
            Step(ref same, initial, 417, true);
            if (same.Command != default || same.HeldMagazine.HasValue || same.DroppedMagazine(417) != null)
                throw new InvalidOperationException("Held prop still visible after confirmed return.");
        }
        Console.WriteLine("VR same-item return, partial and empty, outward rejection and confirmation passed.");
        Console.WriteLine("VR inventory pull: overlap, cancellation, grip ownership, early release, zero reserve and replacement passed.");
    }

    private static void VerifyScarabSlider(ScarabReloadMount mount)
    {
        Vector3 target = new(.02f, .06f, -.10f);
        foreach (bool removed in new[] { false, true })
        {
            ScarabReload state = default;
            var ready = mount with { Bolt = target, MagazineOut = removed, Loaded = removed ? 1 : 25, SliderContact = 1 };
            state.Update(ready, true, true, false, null, default, null, 1);
            var initial = new ScarabBoltFingers(target, target + Vector3.UnitX, target, default, Vector3.UnitZ);
            state.UpdateBolt(ready, initial, false, 5);
            if (state.PinchPose) throw new InvalidOperationException("Contact alone posed the glove.");
            state.UpdateBolt(ready, initial, true, 15);
            if (!state.PinchPose) throw new InvalidOperationException("Contact must pose the glove.");
            Vector3 delta = Vector3.UnitZ * .05f;
            state.UpdateBolt(ready, initial with { Index = target + delta }, true, 90);
            state.UpdateBolt(ready, initial with { Grip = target + delta }, true, 110);
            if (state.BoltProgress != 0 || state.Command != default)
                throw new InvalidOperationException("Finger animation or moving the other hand triggered a cycle.");
            state.UpdateBolt(ready, initial with { Grip = target + delta, Tracked = delta }, true, 125);
            uint token = state.Command.Value;
            if ((token & 7) != 4 || state.BoltProgress != 1)
                throw new InvalidOperationException("Missing deliberate slider request.");
            state.UpdateBolt(ready, initial, true, 145);
            if (state.Command.Value != token) throw new InvalidOperationException("Cycle repeated or dropped before ack.");
            state.UpdateBolt(ready with { SlideAck = token }, initial, true, 190);
            if (!state.PinchPose || state.Command != default || !state.OwnsGrip || state.BoltProgress != 1)
                throw new InvalidOperationException("Game acknowledgement released a held visual.");
            state.Update(ready, true, true, false, default, default, null, 250);
            state.UpdateBolt(ready, initial, true, 251);
            if (state.BoltProgress != 1 || state.Command != default)
                throw new InvalidOperationException("An idle grip interrupted a held trigger.");
            state.UpdateBolt(ready, initial, false, 260);
            if (state.PinchPose || state.BoltProgress != 0 || state.BoltGripItem != 0 || state.Command != default)
                throw new InvalidOperationException("Trigger release left the slider captured.");
        }
        Console.WriteLine("SCARAB slider gesture, animation-only rejection and acknowledgement passed.");
    }

    private static void VerifyScarabBoltRelease(ScarabReloadMount mount)
    {
        const uint fire = 0x10000;
        Vector3 target = new(0.03f, 0.08f, -0.10f);
        var loadedOpen = mount with { Loaded = mount.Capacity, BoltOpen = true, Bolt = target };
        float travel = mount.Nova ? 0.034f : 0.040f;
        var ready = loadedOpen with { BoltOpen = false };
        ScarabReload state = default;
        if (state.RouteButton(fire, loadedOpen, true, 1) != 0 ||
            state.RouteButton(fire, ready, true, 2) != 0)
            throw new InvalidOperationException("The open bolt or a trigger held through release allowed firing.");
        state.RouteButton(0, ready, true, 3);
        if (state.RouteButton(fire, ready, true, 4) != fire ||
            state.RouteButton(fire, ready with { Loaded = 1, MagazineOut = true }, true, 5) != fire)
            throw new InvalidOperationException("The chambered round should be usable with the magazine removed.");
        foreach (bool useIndex in new[] { true, false })
        {
            state = default;
            state.Update(loadedOpen, true, true, false, null, default, null, 10);
            ScarabBoltFingers At(Vector3 point) => useIndex
                ? new(point, point + Vector3.UnitX, point, point, Vector3.UnitZ)
                : new(point + Vector3.UnitX, point, point, point, Vector3.UnitZ);
            state.UpdateBolt(loadedOpen, At(target + Vector3.UnitX), false, 11);
            state.UpdateBolt(loadedOpen, At(target + Vector3.UnitX), true, 12);
            state.UpdateBolt(loadedOpen with { SliderContact = 1 }, At(target), true, 13);
            if (state.OwnsGrip) throw new InvalidOperationException("The lever accepted a grip held before contact.");
            state.UpdateBolt(loadedOpen, At(target), false, 14);
            var touch = loadedOpen with { SliderContact = useIndex ? 1u : mount.Nova ? 2u : 4u };
            state.UpdateBolt(touch, At(target), true, 15);
            state.UpdateBolt(loadedOpen, At(target - 0.5f * travel * Vector3.UnitZ), true, 16);
            if (!state.OwnsGrip || (mount.Nova ? state.BoltProgress is < 0.45f or > 0.55f : state.BoltProgress != 0) || state.Command != default)
                throw new InvalidOperationException("A partial lever stroke must follow the finger without closing the bolt.");
            state.UpdateBolt(loadedOpen, null, true, 17);
            if (state.OwnsGrip || state.BoltProgress != 0 || state.Command != default)
                throw new InvalidOperationException("Losing the hand must cancel an unfinished lever stroke.");
            state.UpdateBolt(loadedOpen, At(target), false, 18);
            state.UpdateBolt(touch, At(target), true, 19);
            state.UpdateBolt(loadedOpen, At(target - 0.041f * Vector3.UnitZ), true, 90);
            if (!mount.Nova)
            {
                if (state.Command != default || state.BoltProgress != 0)
                    throw new InvalidOperationException("A captured end pose moved before trigger release.");
                state.UpdateBolt(loadedOpen, At(target), false, 91);
            }
            if (state.Command.Item != mount.Item || (state.Command.Value & 7) != 3 || state.BoltProgress != (mount.Nova ? 1 : 0))
                throw new InvalidOperationException("A complete lever stroke must request one bolt release.");
            var release = state.Command;
            state.UpdateBolt(loadedOpen, At(target - 0.050f * Vector3.UnitZ), true, 101);
            if (state.Command != release) throw new InvalidOperationException("The lever repeated its release request.");
            state.UpdateBolt(ready, null, true, 122);
            if (state.Command != default || state.OwnsGrip != mount.Nova)
                throw new InvalidOperationException("The UI release was not acknowledged exactly once.");
            if (mount.Nova) continue;
            state = default;
            state.Update(loadedOpen, true, true, false, null, default, null, 200);
            var palm = loadedOpen with { SliderContact = 8 };
            state.UpdateBolt(palm, At(target), false, 201);
            state.UpdateBolt(loadedOpen, At(target), false, 210);
            state.UpdateBolt(palm, At(target), false, 305);
            if (state.Command != default) throw new InvalidOperationException("Stationary hand triggered a tap.");
            state.UpdateBolt(loadedOpen, At(target + Vector3.UnitX * .1f), false, 330);
            state.UpdateBolt(loadedOpen, At(target + Vector3.UnitX * .05f), false, 391);
            state.UpdateBolt(palm, At(target), false, 430);
            if ((state.Command.Value & 7) != 3) throw new InvalidOperationException("Virtual tap was missed.");
        }
        Console.WriteLine("SCARAB lever contact, index and pinky strokes, tracking loss, and trigger rearming passed.");
    }
}

