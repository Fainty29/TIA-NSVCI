using System;
using System.IO;
using Siemens.Engineering;

namespace TiaNsvci
{
    // Creates a full .zapNN archive of the project as a safety backup
    // before any import into the live project.
    public class ProjectArchiver
    {
        public static string Archive(Project project, string targetDir)
        {
            Directory.CreateDirectory(targetDir);

            // Build a SAFE archive name:
            // - replace dots (e.g. "V2.0") so they aren't seen as extensions
            // - strip other characters that are invalid in file names
            string safeProjectName = SanitizeName(project.Name);

            // TIA does NOT append the archive extension itself - the name is
            // taken literally (confirmed in practice: files were created
            // without any extension). The correct extension depends on the
            // TIA version and is derived from the project file's own
            // extension: ".ap20" -> ".zap20", ".ap21" -> ".zap21", ...
            string projExt = null;
            try
            {
                projExt = project.Path != null
                    ? project.Path.Extension : null;   // e.g. ".ap20"
            }
            catch
            {
                // keep fallback
            }
            string archiveExt = ArchiveExtension.FromProjectExtension(projExt);

            string fileName = safeProjectName + "_Backup_"
                + DateTime.Now.ToString("yyyyMMdd_HHmmss")
                + archiveExt;

            // Compressed = full, self-contained .zap archive.
            project.Archive(
                new DirectoryInfo(targetDir),
                fileName,
                ProjectArchivationMode.Compressed);

            return Path.Combine(targetDir, fileName);
        }

        // Replace dots and invalid characters with underscores.
        private static string SanitizeName(string name)
        {
            // Dots first (the real culprit for "V2.0").
            name = name.Replace('.', '_');

            foreach (char c in Path.GetInvalidFileNameChars())
            {
                name = name.Replace(c, '_');
            }
            return name;
        }
    }
}