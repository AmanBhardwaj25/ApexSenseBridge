using System;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Threading;

namespace ApexSenseBridge.Common
{
    internal sealed class SessionTuningChange
    {
        public uint? TriggerStrengthPercent { get; set; }
        public uint? VibrationStrengthPercent { get; set; }
        public bool? GripMute { get; set; }
        public bool? TriggerEffectsOff { get; set; }
        public uint? TouchpadProfile { get; set; }
        public uint? ApexProfileSlot { get; set; }
        // Present bit, then 5 bits per M1-M4; see src/platform/SessionTuning.h.
        public uint? BackButtonMap { get; set; }
        // 1 DualSense, 2 DualShock 4, 3 Xbox 360; 0 or null leaves it alone.
        public uint? ControllerType { get; set; }
    }

    internal sealed class SessionTuningState
    {
        public uint RequestSequence { get; set; }
        public uint TriggerStrengthPercent { get; set; }
        public uint VibrationStrengthPercent { get; set; }
        public bool GripMute { get; set; }
        public bool TriggerEffectsOff { get; set; }
        public uint TouchpadProfile { get; set; }
        public uint? ApexProfileSlot { get; set; }
        public uint SampleRateHz { get; set; }
        public uint ControllerModel { get; set; }
        public uint BackButtonMap { get; set; }
        // 0 until the engine publishes it (and always 0 with an older engine).
        public uint ControllerType { get; set; }
        public uint ControllerSwitchCounter { get; set; }
        // 1 switched, 2 reverted to the previous type, 3 rejected, 4 failed.
        public uint ControllerSwitchResult { get; set; }
        public uint SaveRequestCounter { get; set; }
        public uint SaveAcknowledged { get; set; }
    }

    internal sealed class SessionTuningClient : IDisposable
    {
        private const uint Magic = 0x54425341;
        private const uint Version = 1;
        private const uint Keep = 0xFFFFFFFFu;
        private const uint NoSlot = 0xFFu;
        private const int BlockSize = 128;
        private const int RequestOffset = 8;
        private const int AppliedOffset = 40;
        private const int RequestedTypeOffset = 88;
        private const int AppliedTypeOffset = 92;
        private const int SwitchCounterOffset = 96;
        private const int SwitchResultOffset = 100;
        private const int SaveCounterOffset = 104;
        private const int SaveAcknowledgedOffset = 108;
        private const int WriterTimeoutMilliseconds = 250;
        private const int ReadAttempts = 8;

        private readonly MemoryMappedFile mapping;
        private readonly MemoryMappedViewAccessor view;
        private readonly string token;
        private bool disposed;

        private SessionTuningClient(string token, MemoryMappedFile mapping, MemoryMappedViewAccessor view)
        {
            this.token = token;
            this.mapping = mapping;
            this.view = view;
        }

        internal static string MappingName(string token)
        {
            return "Local\\ApexSenseBridge.Session." + token + ".Tuning";
        }

        internal static string WriterLockName(string token)
        {
            return "Local\\ApexSenseBridge.Session." + token + ".Tuning.Lock";
        }

        public static SessionTuningClient Open(string token)
        {
            if (token == null || token.Length != 32) return null;
            MemoryMappedFile mapping = null;
            try
            {
                mapping = MemoryMappedFile.OpenExisting(MappingName(token), MemoryMappedFileRights.ReadWrite);
                var view = mapping.CreateViewAccessor(0, BlockSize, MemoryMappedFileAccess.ReadWrite);
                if (view.ReadUInt32(0) != Magic || view.ReadUInt32(4) != Version)
                {
                    view.Dispose();
                    mapping.Dispose();
                    return null;
                }
                return new SessionTuningClient(token, mapping, view);
            }
            catch (FileNotFoundException) { if (mapping != null) mapping.Dispose(); return null; }
            catch (UnauthorizedAccessException) { if (mapping != null) mapping.Dispose(); return null; }
            catch (IOException) { if (mapping != null) mapping.Dispose(); return null; }
        }

        public bool Submit(SessionTuningChange change)
        {
            if (change == null) throw new ArgumentNullException("change");
            if (disposed) return false;
            using (var writerLock = new Mutex(false, WriterLockName(token)))
            {
                try
                {
                    if (!writerLock.WaitOne(WriterTimeoutMilliseconds)) return false;
                }
                catch (AbandonedMutexException) { }
                try
                {
                    var current = view.ReadUInt32(RequestOffset);
                    // Overwriting a request the engine has not acknowledged would lose it,
                    // so the fields left unset here keep their pending values.
                    var pending = current != 0u && (current & 1u) == 0u &&
                        view.ReadUInt32(AppliedOffset + 4) != current;
                    var odd = (current & ~1u) + 1u;
                    view.Write(RequestOffset, odd);
                    Thread.MemoryBarrier();
                    WriteField(4, change.TriggerStrengthPercent, pending);
                    WriteField(8, change.VibrationStrengthPercent, pending);
                    WriteField(12, FlagValue(change.GripMute), pending);
                    WriteField(16, FlagValue(change.TriggerEffectsOff), pending);
                    WriteField(20, change.TouchpadProfile, pending);
                    WriteField(24, change.ApexProfileSlot, pending);
                    WriteField(28, change.BackButtonMap, pending);
                    Thread.MemoryBarrier();
                    view.Write(RequestOffset, odd + 1u);
                    // Outside the sequence: the engine takes this word by itself,
                    // so an untaken request stays pending until it is replaced.
                    if (change.ControllerType.GetValueOrDefault() != 0u)
                        view.Write(RequestedTypeOffset, change.ControllerType.Value);
                    return true;
                }
                finally { writerLock.ReleaseMutex(); }
            }
        }

        // Tells the engine that the save with this counter value is done.
        public void AcknowledgeSave(uint counter)
        {
            if (!disposed && counter != 0u) view.Write(SaveAcknowledgedOffset, counter);
        }

        public SessionTuningState ReadApplied()
        {
            if (disposed) return null;
            for (var attempt = 0; attempt < ReadAttempts; attempt++)
            {
                var before = view.ReadUInt32(AppliedOffset);
                if ((before & 1u) != 0u) { Thread.Yield(); continue; }
                Thread.MemoryBarrier();
                var state = new SessionTuningState
                {
                    RequestSequence = view.ReadUInt32(AppliedOffset + 4),
                    TriggerStrengthPercent = view.ReadUInt32(AppliedOffset + 8),
                    VibrationStrengthPercent = view.ReadUInt32(AppliedOffset + 12),
                    GripMute = view.ReadUInt32(AppliedOffset + 16) == 1u,
                    TriggerEffectsOff = view.ReadUInt32(AppliedOffset + 20) == 1u,
                    TouchpadProfile = view.ReadUInt32(AppliedOffset + 24),
                    SampleRateHz = view.ReadUInt32(AppliedOffset + 32),
                    ControllerModel = view.ReadUInt32(AppliedOffset + 36),
                    BackButtonMap = view.ReadUInt32(AppliedOffset + 40)
                };
                // The engine writes the counters after the values they describe.
                state.ControllerSwitchCounter = view.ReadUInt32(SwitchCounterOffset);
                state.SaveRequestCounter = view.ReadUInt32(SaveCounterOffset);
                Thread.MemoryBarrier();
                state.ControllerType = view.ReadUInt32(AppliedTypeOffset);
                state.ControllerSwitchResult = view.ReadUInt32(SwitchResultOffset);
                state.SaveAcknowledged = view.ReadUInt32(SaveAcknowledgedOffset);
                var slot = view.ReadUInt32(AppliedOffset + 28);
                state.ApexProfileSlot = slot == NoSlot ? (uint?)null : slot;
                Thread.MemoryBarrier();
                if (view.ReadUInt32(AppliedOffset) == before && before != 0u) return state;
                if (before == 0u) return null;
            }
            return null;
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            view.Dispose();
            mapping.Dispose();
        }

        private void WriteField(int offset, uint? value, bool pending)
        {
            if (value.HasValue) view.Write(RequestOffset + offset, value.Value);
            else if (!pending) view.Write(RequestOffset + offset, Keep);
        }

        private static uint? FlagValue(bool? value)
        {
            if (!value.HasValue) return null;
            return value.Value ? 1u : 0u;
        }
    }
}
