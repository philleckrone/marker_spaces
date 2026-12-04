using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using System.Xml;
using Microsoft.Win32;
using Paratext.PluginInterfaces;

namespace MarkerSpaces
{
    /// <summary>
    /// Paratext plugin that adds Tools > Marker Spaces... to Scripture windows. It lists the
    /// spacing problems around markers that the CMS check MarkerSpace finds, one row per problem,
    /// and fixes the ticked ones in the chapters the user may edit, leaving the others unchanged
    /// and listed, as Paratext does.
    /// </summary>
    public class MarkerSpacesPlugin : IParatextStandalonePlugin
    {
        public const string PluginName = "Marker Spaces";
        public const string PublisherName = "Phil Leckrone (SIL)";

        private const string DefaultProjectsDir = @"C:\My Paratext 9 Projects";

        /// <summary>The open window of each project (by project ID): a second click brings it to the front.</summary>
        private static readonly Dictionary<string, Form> OpenWindows = new Dictionary<string, Form>();

        public string Name
        {
            get { return PluginName; }
        }

        public Version Version
        {
            get { return new Version(Strings.ToolVersion); }
        }

        public string VersionString
        {
            get { return Strings.ToolVersion; }
        }

        public string Publisher
        {
            get { return PublisherName; }
        }

        public IEnumerable<PluginMenuEntry> PluginMenuEntries
        {
            get
            {
                if (Loaded == null) Loaded = this;
                var entry = new PluginMenuEntry(Strings.English().MenuText, OnMenuClicked, PluginMenuLocation.ScrTextTools);
                entry.LocalizedTextNeeded += LocalizeMenuText;
                yield return entry;
            }
        }

        /// <summary>Menu text in Paratext's interface language; null keeps English.</summary>
        internal static string LocalizeMenuText(string defaultText, string locale)
        {
            string lang = string.IsNullOrEmpty(locale) ? "" : locale.ToLowerInvariant();
            if (lang.StartsWith("es", StringComparison.Ordinal)) return Strings.Spanish().MenuText;
            if (lang.StartsWith("fr", StringComparison.Ordinal)) return Strings.French().MenuText;
            return null;
        }

        public string GetDescription(string locale)
        {
            return Strings.For(locale).Description;
        }

        public IDataFileMerger GetMerger(IPluginHost host, string dataIdentifier)
        {
            return null;   // the plugin keeps no project data
        }

        private void OnMenuClicked(IPluginHost host, IParatextChildState state)
        {
            Strings strings = Strings.For(UiLocale(host));
            Exception error;
            string problem = OpenFor(host, state != null ? state.Project : null, strings, out error);
            if (problem != null) Report(host, strings, problem, error);
        }

        /// <summary>The instance Paratext loaded (the one whose menu entries it asked for): External.Open passes it to
        /// the project API (CanEdit, RequestWriteLock), as the menu does.</summary>
        internal static MarkerSpacesPlugin Loaded;

        /// <summary>Opens (or brings to the front) the project's window. The menu and External.Open (Publication
        /// Readiness) both come here. Null = opened, else the message to show.</summary>
        internal string OpenFor(IPluginHost host, IProject project, Strings strings, out Exception error)
        {
            error = null;
            try
            {
                if (project == null || project.IsResource) return strings.OpenProjectFirst;
                string id = project.ID ?? project.ShortName;
                Form open;
                if (OpenWindows.TryGetValue(id, out open) && !open.IsDisposed)
                {
                    if (open.WindowState == FormWindowState.Minimized) open.WindowState = FormWindowState.Normal;
                    open.Activate();
                    return null;
                }
                // Not modal, so the user can look at the text in Paratext beside the list.
                var source = new ParatextBookSource(this, host, project, strings);
                var form = new MarkerSpacesForm(source, strings);
                OpenWindows[id] = form;
                form.FormClosed += delegate
                {
                    OpenWindows.Remove(id);
                    form.Dispose();
                };
                form.Show();
                return null;
            }
            catch (Exception ex)
            {
                // Never let an error escape into Paratext.
                error = ex;
                return string.Format(strings.Error, ex.Message);
            }
        }

        private void Report(IPluginHost host, Strings strings, string message, Exception ex)
        {
            try
            {
                if (host != null)
                    host.Log(this, message + (ex != null ? "\n" + ex : ""));
            }
            catch (Exception) { }
            MessageBox.Show(message, strings.Title, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        private static string UiLocale(IPluginHost host)
        {
            try
            {
                if (host != null && host.UserSettings != null)
                    return host.UserSettings.UiLocale;
            }
            catch (Exception) { }
            return null;
        }

        /// <summary>
        /// The Paratext projects folder: Settings_Directory under SOFTWARE\Paratext\8 (Paratext 9
        /// still uses that key), checked in both registry views, then for the current user.
        /// Same as the AutoCorrect plugin.
        /// </summary>
        internal static string ProjectsDirectory()
        {
            foreach (RegistryView view in new[] { RegistryView.Registry32, RegistryView.Registry64 })
            {
                string dir = ReadSettingsDirectory(RegistryHive.LocalMachine, view);
                if (dir != null) return dir;
            }
            string user = ReadSettingsDirectory(RegistryHive.CurrentUser, RegistryView.Default);
            return user ?? DefaultProjectsDir;
        }

        private static string ReadSettingsDirectory(RegistryHive hive, RegistryView view)
        {
            try
            {
                using (RegistryKey root = RegistryKey.OpenBaseKey(hive, view))
                using (RegistryKey key = root.OpenSubKey(@"SOFTWARE\Paratext\8"))
                {
                    if (key == null) return null;
                    string dir = key.GetValue("Settings_Directory") as string;
                    if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
                        return dir.TrimEnd('\\');
                }
            }
            catch (Exception) { }
            return null;
        }

        /// <summary>
        /// The project's folder: projectsDir\shortName when its Settings.xml Guid matches the
        /// project ID (or has no readable Guid); otherwise the subfolder whose Guid matches.
        /// Same as the AutoCorrect plugin.
        /// </summary>
        internal static string ResolveProjectDir(string projectsDir, string shortName, string projectId)
        {
            if (string.IsNullOrEmpty(projectsDir) || !Directory.Exists(projectsDir)) return null;

            string byName = null;
            if (!string.IsNullOrEmpty(shortName))
            {
                string candidate = Path.Combine(projectsDir, shortName);
                string settings = Path.Combine(candidate, "Settings.xml");
                if (File.Exists(settings))
                {
                    byName = candidate;
                    string guid = ReadProjectGuid(settings);
                    if (guid == null || string.IsNullOrEmpty(projectId) || SameId(guid, projectId))
                        return candidate;
                }
            }

            if (string.IsNullOrEmpty(projectId)) return byName;
            try
            {
                foreach (string dir in Directory.GetDirectories(projectsDir))
                {
                    string settings = Path.Combine(dir, "Settings.xml");
                    if (File.Exists(settings) && SameId(ReadProjectGuid(settings), projectId))
                        return dir;
                }
            }
            catch (Exception) { }
            return byName;
        }

        private static bool SameId(string a, string b)
        {
            return a != null && b != null && string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);
        }

        internal static string ReadProjectGuid(string settingsPath)
        {
            try
            {
                var xmlSettings = new XmlReaderSettings();
                xmlSettings.DtdProcessing = DtdProcessing.Ignore;
                using (XmlReader reader = XmlReader.Create(settingsPath, xmlSettings))
                {
                    if (reader.ReadToFollowing("Guid"))
                    {
                        string guid = reader.ReadElementContentAsString();
                        return string.IsNullOrEmpty(guid) ? null : guid.Trim();
                    }
                }
            }
            catch (Exception) { }
            return null;
        }
    }

    /// <summary>For Publication Readiness (1.14): a double-click on a Marker Spaces line there opens this window on the project, as
    /// the Tools menu does. Found by reflection by assembly and type name; keep the signature.</summary>
    public static class External
    {
        /// <summary>Null = opened, else why not (Publication Readiness shows it). arg is not used.</summary>
        public static string Open(IPluginHost host, IProject project, string locale, string arg)
        {
            MarkerSpacesPlugin plugin = MarkerSpacesPlugin.Loaded ?? new MarkerSpacesPlugin();
            Exception error;
            string problem = plugin.OpenFor(host, project, Strings.For(locale), out error);
            if (problem != null && host != null)
            {
                try { host.Log(plugin, problem + (error != null ? "\n" + error : "")); }
                catch (Exception) { }
            }
            return problem;
        }
    }

    /// <summary>
    /// The plugin API's view of a project. Text comes in and goes out through Paratext
    /// (GetUSFM / PutUSFM), which normalizes it as its own editor does; permissions are
    /// Paratext's own (ProjectUserAccess.xml); each write takes a lock on just that chapter.
    /// </summary>
    internal sealed class ParatextBookSource : IBookSource
    {
        private readonly IPluginObject plugin;
        private readonly IPluginHost host;
        private readonly IProject project;
        private readonly List<BookId> books;
        private readonly Strings strings;
        private string backupDirectory;
        private string projectDirectory;
        private bool projectDirectoryResolved;

        public ParatextBookSource(IPluginObject plugin, IPluginHost host, IProject project, Strings strings)
        {
            this.plugin = plugin;
            this.host = host;
            this.project = project;
            this.strings = strings;
            books = project.AvailableBooks.OrderBy(b => b.Number).Select(b => new BookId(b.Number, b.Code)).ToList();
        }

        public string ProjectName
        {
            get { return project.ShortName; }
        }

        public IList<BookId> Books
        {
            get { return books; }
        }

        public string GetBook(int bookNum)
        {
            return project.GetUSFM(bookNum, 0);
        }

        public string GetChapter(int bookNum, int chapter)
        {
            return project.GetUSFM(bookNum, chapter);
        }

        public bool CanEdit(int bookNum, int chapter)
        {
            return project.CanEdit(plugin, bookNum, chapter);
        }

        public WriteOutcome WriteChapter(int bookNum, int chapter, string usfm, out string error)
        {
            error = null;
            // RequestWriteLock returns null when the user may not edit the chapter or someone
            // else holds the lock. The lock is held only for this one write.
            IWriteLock writeLock = project.RequestWriteLock(plugin, ReleaseRequested, bookNum, chapter);
            if (writeLock == null)
                return CanEdit(bookNum, chapter) ? WriteOutcome.Busy : WriteOutcome.NoPermission;
            try
            {
                project.PutUSFM(writeLock, usfm, bookNum);
                writeLock.SendNotifications();
                return WriteOutcome.Written;
            }
            catch (Exception ex)
            {
                error = ex.InnerException != null ? ex.InnerException.Message : ex.Message;
                return error.IndexOf("permission", StringComparison.OrdinalIgnoreCase) >= 0
                    ? WriteOutcome.NoPermission : WriteOutcome.Failed;
            }
            finally
            {
                writeLock.Dispose();
            }
        }

        private static void ReleaseRequested(IWriteLock writeLock)
        {
            // Each lock is released right after its write, so there is nothing to hand back early.
        }

        /// <summary>
        /// Makes a history point and confirms it. IProject.MakeHistoryPoint is void and Paratext's
        /// commit fails silently (for example when it cannot lock the whole project); without
        /// force it also makes no point when nothing changed since the last one. So the commit
        /// is forced, and the point counts as made only if the project's Mercurial changelog
        /// (.hg\store\00changelog.*) changed.
        /// </summary>
        public bool MakeHistoryPoint(string message, out string error)
        {
            error = null;
            string dir = ProjectDirectory;
            string store = dir != null ? Path.Combine(Path.Combine(dir, ".hg"), "store") : null;
            if (store == null || !Directory.Exists(store))
            {
                error = strings.HistoryNoFolder;
                return false;
            }
            string before = ChangelogState(store);
            try
            {
                project.MakeHistoryPoint(message, true);
            }
            catch (Exception ex)
            {
                error = ex.InnerException != null ? ex.InnerException.Message : ex.Message;
                return false;
            }
            if (ChangelogState(store) == before)
            {
                error = strings.HistoryNotRecorded;
                return false;
            }
            return true;
        }

        /// <summary>Size and time of each 00changelog.* file: changes with every commit.</summary>
        private static string ChangelogState(string store)
        {
            var parts = new List<string>();
            foreach (string path in Directory.GetFiles(store, "00changelog.*").OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
            {
                var info = new FileInfo(path);
                parts.Add(info.Name + ":" + info.Length + ":" + info.LastWriteTimeUtc.Ticks);
            }
            return string.Join("|", parts.ToArray());
        }

        /// <summary>The project's folder (null when it cannot be found).</summary>
        public string ProjectDirectory
        {
            get
            {
                if (!projectDirectoryResolved)
                {
                    projectDirectory = MarkerSpacesPlugin.ResolveProjectDir(
                        MarkerSpacesPlugin.ProjectsDirectory(), project.ShortName, project.ID);
                    projectDirectoryResolved = true;
                }
                return projectDirectory;
            }
        }

        public string BackupDirectory
        {
            get
            {
                if (backupDirectory == null)
                {
                    string dir = ProjectDirectory;
                    backupDirectory = dir != null
                        ? Path.Combine(Path.Combine(dir, "local"), "MarkerSpaces")
                        : Path.Combine(Path.Combine(Path.GetTempPath(), "MarkerSpaces"), project.ShortName);
                }
                return backupDirectory;
            }
        }

        /// <summary>Moves the project's open text window (or a new one) to the verse.</summary>
        public void GoTo(int bookNum, int chapter, int verse)
        {
            IVerseRef reference = project.Versification.CreateReference(bookNum, chapter, verse);
            host.OpenTextWindowFor(project, OpenWindowBehavior.UseExisting, reference);
        }
    }
}
