using System;
using System.IO;

namespace TiaNsvci
{
    // Writes an export file into the master only once it was produced
    // successfully. The exporters used to delete the master file and then let
    // Openness write it; when that call failed (or a post-processing step
    // threw), the master file was simply gone and the next commit
    // (`git add -A`) recorded the deletion. Openness cannot write over an
    // existing file, so the write goes to an empty staging folder in %TEMP%
    // (with the real file name - GenerateSource checks the extension) and the
    // result then replaces the target in one step.
    public static class StagedFile
    {
        private const string StagingPrefix = "TiaNsvci_Stage_";
        private const string NewSuffix = ".nsvci-new";

        // Let 'write' produce the file at the staged path it is given, then
        // replace 'targetPath' with it. If 'write' throws or produces nothing,
        // the target is left untouched and the exception propagates.
        public static void Write(string targetPath, Action<string> write)
        {
            string dir = NewStagingDir();
            try
            {
                string staged = Path.Combine(dir, Path.GetFileName(targetPath));
                write(staged);
                if (!File.Exists(staged))
                {
                    throw new IOException(string.Format(
                        Strings.StagedFile_NothingWritten, Path.GetFileName(targetPath)));
                }
                Commit(staged, targetPath);
            }
            finally
            {
                TryDeleteDir(dir);
            }
        }

        // Empty folder in %TEMP% for one staged write. Caller deletes it
        // (TryDeleteDir) when done.
        public static string NewStagingDir()
        {
            string dir = Path.Combine(Path.GetTempPath(),
                StagingPrefix + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            return dir;
        }

        // Replace 'targetPath' with a copy of 'sourcePath'. The copy goes to a
        // sibling "<target>.nsvci-new" first (staging may sit on another
        // drive than the master), then File.Replace swaps it in, so the target
        // is either the old or the new file - never missing or half-written.
        public static void Commit(string sourcePath, string targetPath)
        {
            string fresh = targetPath + NewSuffix;
            File.Copy(sourcePath, fresh, overwrite: true);
            try
            {
                if (File.Exists(targetPath))
                {
                    File.Replace(fresh, targetPath, null, ignoreMetadataErrors: true);
                }
                else
                {
                    File.Move(fresh, targetPath);
                }
            }
            catch
            {
                try { File.Delete(fresh); } catch { /* best effort; target is intact */ }
                throw;
            }
        }

        public static void TryDeleteDir(string dir)
        {
            try
            {
                if (dir != null && Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
            }
            catch { /* temp leftover only; nothing in the master depends on it */ }
        }
    }
}
