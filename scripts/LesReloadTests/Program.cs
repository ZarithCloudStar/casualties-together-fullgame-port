using System;
using System.Collections.Generic;
using System.Reflection;
using LiteEntitySystem;
using LiteEntitySystem.Internal;
using LiteEntitySystem.Transport;
using Together;

static class Program {
    static int checks;
    static readonly MethodInfo ServerTick = typeof(ServerEntityManager)
        .GetMethod("OnLogicTick", BindingFlags.Instance | BindingFlags.NonPublic);

    static void Check(bool result, string label) {
        if (!result) throw new InvalidOperationException(label);
        ++checks;
        Console.WriteLine("PASS " + label);
    }

    static byte[] SendBaseline(ServerEntityManager server, MemoryPeer wire) {
        for (int i = 0; i < 3 && wire.Reliable.Count == 0; i++) ServerTick.Invoke(server, null);
        byte[] payload = wire.Reliable.Dequeue();
        Check(payload.Length >= 2 && payload[1] == 3, "real LES reliable baseline packet");
        return payload;
    }

    static void RejectDiff(byte[] bytes, int size, int offset, string expected) {
        try { LesStateValidation.Validate(bytes, size, offset, size - offset, 53); }
        catch (InvalidLesStateException ex) {
            Check(ex.Message.Contains(expected) && ex.Message.Contains("tick=53"), expected);
            return;
        }
        throw new InvalidOperationException("Accepted an invalid LES state: " + expected);
    }

    static void CheckStateValidation(ClientEntityManager manager) {
        LesStateValidation.Validate(Array.Empty<byte>(), 0, 0, 0, 53);
        LesStateValidation.Validate(new byte[] { 4, 0, 1, 0 }, 4, 0, 4, 53);
        LesStateValidation.Validate(new byte[] { 255, 5, 0, 1, 0, 255, 4, 0, 2, 0, 0 }, 10, 1, 9, 53);
        Check(true, "valid records and empty baseline diff sections remain accepted");
        RejectDiff(new byte[] { 0, 0, 1, 0 }, 4, 0, "length=0");
        RejectDiff(new byte[] { 3, 0, 1, 0 }, 4, 0, "length=3");
        RejectDiff(new byte[] { 5, 0, 1, 0, 0 }, 4, 0, "remaining=4");
        RejectDiff(new byte[] { 4, 0, 1 }, 3, 0, "truncated diff header");
        RejectDiff(new byte[] { 4, 0, 0, 0 }, 4, 0, "entity=0");
        RejectDiff(new byte[4], 4, 5, "invalid diff span");

        const BindingFlags fields = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
        var stateType = typeof(ClientEntityManager).Assembly.GetType("LiteEntitySystem.Internal.ServerStateData", true);
        var preload = stateType.GetMethod("PreloadRPCs", fields, null, new[] { typeof(int) }, null);
        var prefix = typeof(LesStateValidation).GetMethod("Prefix", BindingFlags.NonPublic | BindingFlags.Static);
        Check(preload != null, "bundled LES contains the production pre-RPC patch target");
        var state = typeof(ClientEntityManager).GetField("_stateA", fields).GetValue(manager);
        var parameters = prefix.GetParameters();
        object[] arguments = new object[parameters.Length];
        for (int i = 0; i < parameters.Length; i++) {
            var field = stateType.GetField(parameters[i].Name.Substring(3), fields);
            Check(field?.FieldType == parameters[i].ParameterType, "prefix field binding " + parameters[i].Name);
            arguments[i] = field.GetValue(state);
        }
        prefix.Invoke(null, arguments);
        Check(true, "production prefix accepts a real decompressed LES baseline");

        // Mutate a detached buffer to exercise the production prefix without
        // feeding invalid state to the unpatched library or opening a socket.
        var baselineBytes = (byte[])arguments[0];
        int baselineSize = (int)arguments[1];
        var invalid = new byte[baselineSize + 4];
        Array.Copy(baselineBytes, invalid, baselineSize);
        invalid[baselineSize + 2] = 1;
        arguments[0] = invalid;
        arguments[1] = invalid.Length;
        arguments[3] = invalid.Length - (int)arguments[2];
        try { prefix.Invoke(null, arguments); }
        catch (TargetInvocationException ex) when (ex.InnerException is InvalidLesStateException) {
            Check(true, "production prefix rejects a completed state with zero-length diff");
            return;
        }
        throw new InvalidOperationException("The production LES prefix did not reject the invalid state.");
    }

    static void Main() {
        var wire = new MemoryPeer();
        var server = new ServerEntityManager(new Types(), 10, 30, ServerSendRate.EqualToFPS);
        var previous = new ClientEntityManager(new Types(), new MemoryPeer(), 10);
        var local = server.AddEntity<Row>(row => row.Value.Value = 17);
        var carried = server.AddEntity<Row>(row => row.Value.Value = 32);
        var stale = server.AddEntity<Row>(row => row.Value.Value = -1);
        EntitySharedReference staleId = stale;
        var player = server.AddPlayer(wire);
        server.AddController<Controller>(player, local);
        byte[] oldBaseline = SendBaseline(server, wire);
        Check(previous.Deserialize(oldBaseline) == DeserializeResult.Done, "initial baseline applies");
        CheckStateValidation(previous);
        Check(previous.GetEntityById<Row>(staleId) != null, "old entity exists before reload");
        int expectedCount = previous.EntitiesCount - 1; // The old world's extra row must be absent.
        stale.Destroy();
        server.RequestFullBaseline(player);
        Check(previous.Deserialize(SendBaseline(server, wire)) == DeserializeResult.Done &&
            previous.GetEntityById<Row>(staleId) != null, "baseline alone leaves a missed deletion behind");

        // Each reconnect creates a new client manager and consumes a normal baseline.
        server.RemovePlayer(player);
        if (!local.IsDestroyed) local.Destroy();
        for (int i = 0; i < 2; i++) {
            var rejoinWire = new MemoryPeer();
            var rejoined = server.AddPlayer(rejoinWire);
            var rejoinedClient = new ClientEntityManager(new Types(), new MemoryPeer(), 10);
            var restored = server.AddEntity<Row>(row => row.Value.Value = 17);
            server.AddController<Controller>(rejoined, restored);
            Check(!ReferenceEquals(rejoined, player), "ordinary rejoin has a fresh server connection instance");
            Check(rejoinedClient.Deserialize(SendBaseline(server, rejoinWire)) == DeserializeResult.Done,
                "ordinary rejoin accepts the unwrapped LES baseline");
            Check(rejoinedClient.GetEntityById<Row>(staleId) == null &&
                rejoinedClient.GetEntityById<Row>(restored)?.IsLocalControlled == true &&
                rejoinedClient.GetEntityById<Row>(carried)?.Value.Value == 32 && rejoinedClient.EntitiesCount == expectedCount,
                "ordinary rejoin has the expected pawn and gear without stale or extra entities");
            server.RemovePlayer(rejoined);
            if (!restored.IsDestroyed) restored.Destroy();
        }
        Console.WriteLine($"LES reload: {checks} checks passed. No sockets.");
    }

    sealed class Row : PawnLogic {
        internal SyncVar<int> Value;
        internal Row(EntityParams parameters) : base(parameters) { }
    }

    sealed class Controller : HumanControllerLogic<int, Row> {
        internal Controller(EntityParams parameters) : base(parameters) { }
    }

    sealed class Types : EntityTypesMap {
        internal Types() {
            EntityClassInfo<Row>.ClassId = 2;
            RegisteredTypes.Add(typeof(Row), new RegisteredTypeInfo(2, "Row", e => new Row(e)));
            EntityClassInfo<Controller>.ClassId = 3;
            RegisteredTypes.Add(typeof(Controller), new RegisteredTypeInfo(3, "Controller", e => new Controller(e)));
            MaxId = 3;
        }
    }

    sealed class MemoryPeer : AbstractNetPeer {
        internal readonly Queue<byte[]> Reliable = new();
        public override void SendReliableOrdered(ReadOnlySpan<byte> data) => Reliable.Enqueue(data.ToArray());
        public override void SendUnreliable(ReadOnlySpan<byte> data) { }
        public override void TriggerSend() { }
        public override int GetMaxUnreliablePacketSize() => 1000;
    }
}
