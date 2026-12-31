using ApexSenseBridge.Common;
using ApexSenseBridgeTray.Models;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace ApexSenseBridgeTray.Services
{
    // Blocked games: while one runs no session does, so the game sees the real controller.
    public partial class ProcessMonitorService
    {
        private sealed class Blocker
        {
            internal SupportedGame Game;
            internal string ExecutableTitle, FolderName, FileName;
            internal long CreationTicks;
        }

        // A launcher hands over to the game: nothing comes back for this long.
        internal static readonly TimeSpan BlockedResumeDelay = TimeSpan.FromSeconds(10);
        private readonly object blockLock = new object();
        private readonly Dictionary<uint, Blocker> blockers = new Dictionary<uint, Blocker>();
        private readonly Dictionary<string, Blocker> libraryBlockers =
            new Dictionary<string, Blocker>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<uint> blockSeen = new HashSet<uint>();
        private DateTime resumeAtUtc;
        private bool blocking;
        private volatile bool firstSweepDone;

        // true when the first blocked game appears, false when the last is gone.
        internal event Action<bool> BlockedChanged;
        internal bool FirstSweepDone { get { return firstSweepDone; } }

        internal bool HasBlockers
        {
            get { lock (blockLock) return blocking; }
        }

        internal bool IsBlocked(SupportedGame game, string executableTitle, string folderName, string fileName)
        {
            return GameActivationPolicy.BlocksBridge(game, settings, executableTitle, folderName, fileName);
        }

        // A session that was still starting stops a moment after the block.
        internal void WaitForBlockStop(int milliseconds)
        {
            var waited = System.Diagnostics.Stopwatch.StartNew();
            while (HasBlockers && (sessionManager.IsSessionActive || sessionManager.IsBusy) &&
                   waited.ElapsedMilliseconds < milliseconds)
                System.Threading.Thread.Sleep(50);
        }

        private bool StillBlocked(Blocker blocker)
        {
            return IsBlocked(blocker.Game, blocker.ExecutableTitle, blocker.FolderName, blocker.FileName);
        }

        private void BlockIfNeeded(SupportedGame game, uint processId, string executableTitle, string folderName,
            string fileName)
        {
            if (!IsBlocked(game, executableTitle, folderName, fileName)) return;
            long ticks;
            livenessSource(processId, 0, out ticks);
            Block(new Blocker
            {
                Game = game, ExecutableTitle = executableTitle, FolderName = folderName, FileName = fileName,
                CreationTicks = ticks
            }, processId, null);
        }

        private void Block(Blocker blocker, uint processId, string libraryId)
        {
            bool first;
            lock (blockLock)
            {
                if (libraryId != null) libraryBlockers[libraryId] = blocker;
                else blockers[processId] = blocker;
                first = !blocking;
                blocking = true;
            }
            if (first) LogDetection("Blocked game running: '" + CustomAppPrivacy.LogName(blocker.Game) +
                "'. The bridge stays off until it closes.");
            StopForBlock();
            var handler = BlockedChanged;
            if (first && handler != null) handler(true);
        }

        private void StopForBlock()
        {
            lock (sessionStateLock)
            {
                processSession.Clear();
                libraryRunningId = null;
            }
            if (sessionManager.IsSessionActive || sessionManager.IsBusy)
                sessionManager.StopSession("A blocked game is running");
        }

        private void UnblockLibrary(string libraryId)
        {
            lock (blockLock)
            {
                var removed = libraryId == null ? libraryBlockers.Count > 0 : libraryBlockers.ContainsKey(libraryId);
                if (!removed) return;
                if (libraryId == null) libraryBlockers.Clear();
                else libraryBlockers.Remove(libraryId);
                resumeAtUtc = retryClock() + BlockedResumeDelay;
            }
        }

        // Drops blockers that exited or are no longer blocked, and adds a running
        // session's game that has just been blocked.
        internal void UpdateBlockers()
        {
            SupportedGame active = null;
            uint[] activeIds = null;
            lock (sessionStateLock)
            {
                if (processSession.HasSession)
                {
                    active = processSession.ActiveGame;
                    activeIds = processSession.GetProcessIds();
                }
            }
            if (active != null && IsBlocked(active, null, null, null))
                foreach (var processId in activeIds) BlockIfNeeded(active, processId, null, null, null);

            bool cleared = false;
            KeyValuePair<uint, Blocker>[] current;
            lock (blockLock) current = blockers.ToArray();
            foreach (var entry in current)
            {
                long ticks;
                var state = livenessSource(entry.Key, entry.Value.CreationTicks, out ticks);
                var exited = state == ProcessLivenessState.Exited || state == ProcessLivenessState.Replaced;
                if (!exited && StillBlocked(entry.Value)) continue;
                lock (blockLock)
                {
                    blockers.Remove(entry.Key);
                    if (exited) resumeAtUtc = retryClock() + BlockedResumeDelay;
                }
            }
            bool stillBlocking;
            lock (blockLock)
            {
                foreach (var id in libraryBlockers.Where(e => !StillBlocked(e.Value)).Select(e => e.Key).ToList())
                    libraryBlockers.Remove(id);
                // Unblocked by the user: no reason to wait.
                if (blockers.Count == 0 && libraryBlockers.Count == 0 && blocking && retryClock() >= resumeAtUtc)
                {
                    blocking = false;
                    cleared = true;
                }
                stillBlocking = blocking && (blockers.Count > 0 || libraryBlockers.Count > 0);
            }
            if (stillBlocking && (sessionManager.IsSessionActive || sessionManager.IsBusy)) StopForBlock();
            if (!cleared) return;
            LogDetection("No blocked game is running any more.");
            ForceCheck();
            var handler = BlockedChanged;
            if (handler != null) handler(false);
        }

        // For when the ordinary scan is not running: a game has the session, or
        // automatic detection is off.
        internal void ScanForBlocked()
        {
            var processIds = processIdSource();
            if (processIds == null || processIds.Length == 0) return;
            var fresh = new List<uint>();
            lock (blockLock)
            {
                blockSeen.IntersectWith(processIds);
                foreach (var processId in processIds)
                    if (processId != 0 && blockSeen.Add(processId)) fresh.Add(processId);
            }
            foreach (var processId in fresh)
            {
                var path = processPathSource(processId);
                if (string.IsNullOrWhiteSpace(path)) continue;
                var fileName = Path.GetFileName(path);
                if (IsSystemOrIgnoredProcess(fileName)) continue;
                var title = Path.GetFileNameWithoutExtension(path);
                var folder = GetParentFolderName(path);
                SupportedGame game;
                string matchedBy;
                if (!TryResolveGame(path, title, folder, fileName, out game, out matchedBy) &&
                    !TryMatchActiveInstallFolder(path, out game, out matchedBy)) continue;
                BlockIfNeeded(game, processId, title, folder, fileName);
            }
        }
    }
}
