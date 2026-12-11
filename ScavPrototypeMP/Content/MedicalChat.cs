using System;
using System.Collections.Generic;
using LiteNetLib;
using LiteNetLib.Utils;
using UnityEngine;

namespace Together;

internal static class MedicalChat {
    internal enum Action : byte { Injection = 1, Bandage, ProsthesisRepair, ProsthesisRemoval, Treatment }

    internal static readonly MaxCapacityQueue<Chat.ChatMsgContainer> History = new(Chat.MAX_MESSAGES_HISTORY_COUNT);
    static readonly Dictionary<(knetid actor, knetid patient, Action action), double> recent = new();
    static uint sequence, lastReceived;
    static bool hadAuditAccess;

    static bool CanReadAudit => Net.IsServer || (Net.IsClient && Con.client_isadmin && Con.client_adminmode);

    internal static void Publish(ScavPlayer actor, ScavPlayer patient, Action action) {
        if (!Net.IsRunning || !Net.IsServer || actor == null || patient == null || ReferenceEquals(actor, patient) ||
            !ScavPlayer.TryGetPlayerFromClientId(actor.playerId, out var currentActor) || !ReferenceEquals(currentActor, actor) ||
            !ScavPlayer.TryGetPlayerFromClientId(patient.playerId, out var currentPatient) || !ReferenceEquals(currentPatient, patient))
            return;

        double now = Time.realtimeSinceStartupAsDouble;
        var key = (actor.playerId, patient.playerId, action);
        bool continued = recent.TryGetValue(key, out double last) && now - last < 4;
        if (recent.Count >= 512 && !recent.ContainsKey(key)) {
            foreach (var entry in new List<(knetid actor, knetid patient, Action action)>(recent.Keys)) {
                if (now - recent[entry] >= 4)
                    recent.Remove(entry);
            }
            if (recent.Count >= 512)
                return;
        }
        recent[key] = now;
        if (continued)
            return;

        uint eventId = ++sequence;
        SessionLogGame.MedicalChatAction(action);
        foreach (var viewer in ScavPlayer.AllPlayers) {
            bool auditOnly = viewer != actor && viewer != patient;
            if (viewer.IsLocal) {
                Add(actor, patient, action, auditOnly);
                continue;
            }
            if (auditOnly && !Con.server_admins.Contains(viewer))
                continue;
            var writer = Net.CreateWriter(NetmsgId.CLIENT_ChatMessage);
            writer.Put(Chat.PrivateMedicalMessageType);
            writer.Put(eventId);
            writer.Put((byte)action);
            writer.Put(auditOnly);
            writer.Put(actor.playerId);
            writer.Put(patient.playerId);
            Net.Server_SendToClients(DeliveryMethod.ReliableOrdered, writer, viewer.playerId);
        }
    }

    internal static void Receive(NetDataReader reader) {
        const int PayloadBytes = sizeof(uint) + sizeof(byte) + sizeof(bool) + 2 * sizeof(ushort);
        if (!Net.IsClient || reader.AvailableBytes != PayloadBytes || ScavPlayer.LocalPlayer == null)
            return;
        uint eventId = reader.GetUInt();
        var action = (Action)reader.GetByte();
        bool auditOnly = reader.GetBool();
        reader.Get(out knetid actor);
        reader.Get(out knetid patient);
        knetid local = ScavPlayer.LocalPlayer.playerId;
        if (eventId <= lastReceived || action < Action.Injection || action > Action.Treatment ||
            actor.Equals(patient) || (auditOnly ? !CanReadAudit : (!local.Equals(actor) && !local.Equals(patient))) ||
            !ScavPlayer.TryGetPlayerFromClientId(actor, out var actorPlayer) ||
            !ScavPlayer.TryGetPlayerFromClientId(patient, out var patientPlayer))
            return;
        lastReceived = eventId;
        Add(actorPlayer, patientPlayer, action, auditOnly);
    }

    static void Add(ScavPlayer actor, ScavPlayer patient, Action action, bool auditOnly) {
        string locale = action switch {
            Action.Injection => "p6_chat_med_injection",
            Action.Bandage => "p6_chat_med_bandage",
            Action.ProsthesisRepair => "p6_chat_med_repair",
            Action.ProsthesisRemoval => "p6_chat_med_removal",
            _ => "p6_chat_med_treatment",
        };
        string actorName = SessionLog.OneLine(actor.playerName);
        string patientName = SessionLog.OneLine(patient.playerName);
        string line;
        try {
            line = string.Format(Lang.Get(locale), actorName, patientName);
        } catch (FormatException) {
            line = $"{actorName} → {patientName}";
        }
        hadAuditAccess |= auditOnly;
        History.Enqueue(Chat.ChatMsgContainer.MedicalLine(line, auditOnly));
        Chat.OnMedicalMessage();
    }

    internal static void RecheckAuditAccess() {
        bool canRead = CanReadAudit;
        if (hadAuditAccess && !canRead) {
            int count = History.Count;
            for (int i = 0; i < count; i++) {
                var entry = History.Dequeue();
                if (!entry.medicalAuditOnly)
                    History.Enqueue(entry);
            }
            Chat.OnMedicalAuditRevoked();
        }
        hadAuditAccess = canRead;
    }

    internal static void Reset() {
        History.Clear();
        recent.Clear();
        sequence = lastReceived = 0;
        hadAuditAccess = false;
    }
}
