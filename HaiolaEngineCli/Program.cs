using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using WordSend;

namespace HaiolaEngineCli
{
    class Program
    {
        static int Main(string[] args)
        {
            string input = null, output = null, languageId = null, translationId = null, bookOrderPath = null;

            for (int i = 0; i < args.Length; i++)
            {
                switch (args[i])
                {
                    case "--input": input = args[++i]; break;
                    case "--output": output = args[++i]; break;
                    case "--language-id": languageId = args[++i]; break;
                    case "--translation-id": translationId = args[++i]; break;
                    case "--book-order": bookOrderPath = args[++i]; break;
                    case "-h":
                    case "--help":
                        PrintUsage();
                        return 0;
                    default:
                        Console.Error.WriteLine("Unrecognized argument: " + args[i]);
                        PrintUsage();
                        return 2;
                }
            }

            if (string.IsNullOrEmpty(input) || string.IsNullOrEmpty(output) || string.IsNullOrEmpty(languageId))
            {
                PrintUsage();
                return 2;
            }
            if (languageId.Length < 3)
            {
                Console.Error.WriteLine("--language-id must be at least 3 characters.");
                return 2;
            }
            if (string.IsNullOrEmpty(translationId))
                translationId = languageId;
            if (translationId.Length < 3)
            {
                Console.Error.WriteLine("--translation-id must be at least 3 characters.");
                return 2;
            }
            if (string.IsNullOrEmpty(bookOrderPath))
                bookOrderPath = Path.Combine(AppContext.BaseDirectory, "bookorder.txt");

            if (!Directory.Exists(input))
            {
                Console.Error.WriteLine("Input folder not found: " + input);
                return 2;
            }
            if (!File.Exists(bookOrderPath))
            {
                Console.Error.WriteLine("Book order file not found: " + bookOrderPath);
                return 2;
            }

            Directory.CreateDirectory(output);

            // useConsole=false because GUIWriteString below already prints to stdout; leaving both
            // on would print every line twice.
            Logit.useConsole = false;
            Logit.GUIWriteString = s => { Console.WriteLine("PROGRESS: " + s); return true; };

            // UpdateStatus/ShowStatus is called once per XML node while reading a usfx.xml (and
            // again during schema validation) - for a full 66-book Bible that's easily north of a
            // million calls. Printing every one of them floods stdout, and on the SwiftUI side
            // each line becomes an appended, rendered log entry, which is what actually drives the
            // app's memory use and unresponsiveness on large projects. Throttle to a few lines a
            // second; still returns true every time so we never look like a cancellation request.
            Stopwatch statusThrottle = Stopwatch.StartNew();
            TimeSpan statusInterval = TimeSpan.FromMilliseconds(250);
            Logit.UpdateStatus = s =>
            {
                if (statusThrottle.Elapsed >= statusInterval)
                {
                    statusThrottle.Restart();
                    Console.WriteLine("PROGRESS: " + s);
                }
                return true;
            };
            string logFile = Path.Combine(output, "ConversionReport.txt");
            Logit.OpenFile(logFile);

            // Throwaway options file for this one run. Some of the ported engine code (e.g.
            // usfxToHtmlConverter.ConvertUsfxToHtml) calls Options.Write() internally, which would
            // otherwise leave stray .xini/.bak files sitting in the temp directory forever.
            string iniPath = Path.Combine(Path.GetTempPath(), "haiola-convert-" + Guid.NewGuid().ToString("N") + ".xini");

            try
            {
                Options options = new Options(iniPath);
                options.languageId = languageId;
                options.translationId = translationId;
                options.allowedBookList = File.ReadAllText(bookOrderPath);

                SFConverter.scripture = new Scriptures(options);
                SFConverter.scripture.languageCode = languageId;

                // Each stage below is independent and gets its own try/catch: a failure in one
                // (e.g. a malformed xref.xml, an unexpected book code) shouldn't prevent the others
                // from being attempted, mirroring how Haiola's own ProcessOneProject calls
                // PrepareSearchText / ConvertUsfxToPortableHtml / WriteBrowserBibleModule as
                // separate steps rather than one all-or-nothing block.
                string usfxPath = null;
                try
                {
                    usfxPath = LocateOrBuildUsfx(input, output, options);
                }
                catch (Exception ex)
                {
                    Logit.WriteError("Error resolving/converting source to USFX: " + ex.Message);
                    Logit.WriteError(ex.StackTrace);
                }

                if (usfxPath == null)
                {
                    Logit.WriteError("No USFM (*.usfm) files, USX (*.usx) files, or usfx.xml found under " + input);
                }
                else
                {
                    string verseTextXml = null;
                    try
                    {
                        verseTextXml = RunSearchTextAndSql(usfxPath, output, translationId, options);
                    }
                    catch (Exception ex)
                    {
                        Logit.WriteError("Error generating SQL/plain-text/read-aloud output: " + ex.Message);
                        Logit.WriteError(ex.StackTrace);
                    }

                    try
                    {
                        RunHtml(usfxPath, input, output, options, bookOrderPath);
                    }
                    catch (Exception ex)
                    {
                        Logit.WriteError("Error generating HTML: " + ex.Message);
                        Logit.WriteError(ex.StackTrace);
                    }

                    if (verseTextXml != null)
                    {
                        try
                        {
                            RunBrowserBible(usfxPath, verseTextXml, input, output, options, bookOrderPath, translationId);
                        }
                        catch (Exception ex)
                        {
                            Logit.WriteError("Error generating browserBible module: " + ex.Message);
                            Logit.WriteError(ex.StackTrace);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Logit.WriteError("Unhandled error: " + ex.Message);
                Logit.WriteError(ex.StackTrace);
            }
            finally
            {
                Logit.CloseFile();
                TryDeleteFile(iniPath);
                TryDeleteFile(Path.ChangeExtension(iniPath, "bak"));
            }

            if (Logit.loggedError)
            {
                Console.Error.WriteLine("Conversion finished with errors. See " + logFile);
                return 1;
            }
            Console.WriteLine("Conversion finished successfully.");
            return 0;
        }

        static void TryDeleteFile(string path)
        {
            try
            {
                if (File.Exists(path))
                    File.Delete(path);
            }
            catch
            {
                // Best-effort temp file cleanup; not worth failing the run over.
            }
        }

        /// <summary>
        /// Deletes a directory (if present) and recreates it empty, so stale files from a previous
        /// run into the same output folder (e.g. book pages that no longer exist in the source)
        /// don't linger alongside freshly generated ones. Mirrors Haiola's own Utils.DeleteDirectory
        /// calls before each output stage.
        /// </summary>
        static void ResetDirectory(string path)
        {
            if (Directory.Exists(path))
                Directory.Delete(path, true);
            Directory.CreateDirectory(path);
        }

        /// <summary>
        /// Returns the path to a usfx.xml to work from: the input file directly if this is
        /// a USFX project, or a freshly generated one (under output/usfx) if this is USFM/USX.
        /// </summary>
        static string LocateOrBuildUsfx(string input, string output, Options options)
        {
            string existingUsfx = Directory.EnumerateFiles(input, "usfx.xml", SearchOption.AllDirectories).FirstOrDefault();
            if (existingUsfx != null)
            {
                Logit.WriteLine("Using existing USFX file: " + existingUsfx);
                return existingUsfx;
            }

            if (Directory.EnumerateFiles(input, "*.usx", SearchOption.AllDirectories).Any())
            {
                Logit.WriteLine("Detected USX input under " + input);
                return ConvertUsxToUsfx(input, output, options);
            }

            string usfmDir = FindUsfmDirectory(input);
            if (usfmDir == null)
                return null;

            Logit.WriteLine("Converting USFM to USFX from " + usfmDir);
            SFConverter.scripture.assumeAllNested = options.relaxUsfmNesting;
            foreach (string usfmFile in EnumerateUsfmFiles(usfmDir))
                SFConverter.scripture.ReadUSFM(usfmFile, Encoding.UTF8);

            string usfxDir = Path.Combine(output, "usfx");
            ResetDirectory(usfxDir);
            string usfxPath = Path.Combine(usfxDir, "usfx.xml");
            SFConverter.scripture.WriteUSFX(usfxPath);
            // USFM input may already carry ref tags (e.g. round-tripped from Paratext); only add our
            // own if it doesn't, matching Haiola's ConvertUsfmToUsfx.
            FinishUsfx(usfxPath, options, forceReadRefTags: false);
            return usfxPath;
        }

        /// <summary>
        /// Runs the post-WriteUSFX cleanup/validation pipeline: PUA character normalization, adding
        /// cross-reference hotlink tags, and schema validation with fallback recovery.
        /// </summary>
        /// <param name="forceReadRefTags">
        /// USX-derived USFX never carries pre-existing ref tags, so Haiola's ImportUsx always adds
        /// them; USFM-derived USFX might already have them (e.g. from Paratext), so
        /// ConvertUsfmToUsfx only adds them if Scriptures.hasRefTags is false. Pass true for the
        /// former, false for the latter.
        /// </param>
        static void FinishUsfx(string usfxPath, Options options, bool forceReadRefTags)
        {
            // Remember the error state from before this attempt: revisePua/ReadRefTags/ValidateUsfx
            // log their own errors internally (setting Logit.loggedError) even for a problem we go
            // on to fully recover from below. If we do recover, that transient error shouldn't make
            // the overall conversion look like it failed - mirroring Haiola's own ConvertUsfmToUsfx,
            // which restores loggedError the same way after a successful no-hotlinks retry.
            bool errorStateBefore = Logit.loggedError;

            // Cleans up deprecated SIL Private-Use-Area characters (from old legacy-encoded fonts)
            // into standard Unicode. Not needed for the USFX-passthrough path - Haiola's own
            // ImportUsfx (importing an already-complete USFX file) doesn't call this either.
            fileHelper.revisePua(usfxPath);

            if (forceReadRefTags || !SFConverter.scripture.hasRefTags)
            {
                // ReadRefTags scans footnote/cross-reference text for embedded book-name references
                // (e.g. "See Gen 1:1") via bkInfo.bookMatchList, which is only ever populated by
                // WriteDefaultBookNames - never called otherwise in this CLI's pipeline, unlike
                // Haiola's own ConvertUsfmToUsfx/ImportUsx. Without it, bookMatchList stays null and
                // ReadRefTags throws (silently falling back to un-hotlinked cross-references) on any
                // project whose footnotes/xrefs contain parseable text.
                SFConverter.scripture.bkInfo.ReadUsfxVernacularNames(usfxPath);
                SFConverter.scripture.bkInfo.WriteDefaultBookNames(Path.Combine(Path.GetDirectoryName(usfxPath), "BookNames.xml"));

                options.makeHotLinks = true;
                SFConverter.scripture.ReadRefTags(usfxPath);
            }

            if (SFConverter.scripture.ValidateUsfx(usfxPath))
                return;

            string norefPath = Path.ChangeExtension(usfxPath, ".norefxml");
            if (!File.Exists(norefPath))
            {
                Logit.WriteLine("Warning: generated usfx.xml did not fully validate against usfx.xsd; continuing anyway.");
                return;
            }

            Logit.WriteLine("Retrying without expanded cross-reference links after a problem adding them; falling back to the pre-reference-tag usfx.xml.");
            string badPath = Path.ChangeExtension(usfxPath, ".bad");
            if (File.Exists(badPath))
                File.Delete(badPath);
            if (File.Exists(usfxPath))
                File.Move(usfxPath, badPath);
            File.Move(norefPath, usfxPath);
            options.makeHotLinks = false;

            if (SFConverter.scripture.ValidateUsfx(usfxPath))
            {
                Logit.loggedError = errorStateBefore;
                Logit.WriteLine("Validation passed without expanded cross-reference links.");
            }
            else
            {
                Logit.WriteLine("Warning: generated usfx.xml still did not fully validate against usfx.xsd; continuing anyway.");
            }
        }

        /// <summary>
        /// Converts a folder of USX files (searched recursively, so an unzipped DBL/Paratext
        /// bundle works) to USFX. USX-&gt;USFX in one pass produces books out of canonical order
        /// and without &lt;ve/&gt; end-of-verse tags, so - mirroring Haiola's own USX import - we
        /// round-trip through normalized extended USFM and re-write the USFX from that.
        /// </summary>
        static string ConvertUsxToUsfx(string input, string output, Options options)
        {
            string usfxDir = Path.Combine(output, "usfx");
            ResetDirectory(usfxDir);
            string tempUsfx = Path.Combine(usfxDir, "tempusfx.xml");

            Logit.WriteLine("Converting USX to USFX (pass 1 of 2)");
            Usx2Usfx usxConverter = new Usx2Usfx();
            if (!usxConverter.Convert(input, tempUsfx))
                return null;

            string extUsfmDir = Path.Combine(output, "extendedusfm");
            ResetDirectory(extUsfmDir);
            SFConverter.scripture = new Scriptures(options);
            SFConverter.scripture.USFXtoUSFM(tempUsfx, extUsfmDir, options.translationId + ".usfm", true, options);

            Logit.WriteLine("Converting USX to USFX (pass 2 of 2, canonical order)");
            SFConverter.scripture.languageCode = options.languageId;
            SFConverter.scripture.assumeAllNested = options.relaxUsfmNesting;
            SFConverter.ProcessFilespec(Path.Combine(extUsfmDir, "*.usfm"), Encoding.UTF8);

            string usfxPath = Path.Combine(usfxDir, "usfx.xml");
            SFConverter.scripture.WriteUSFX(usfxPath);
            // USX-derived USFX never has pre-existing ref tags, so always add them, matching
            // Haiola's ImportUsx (which calls ReadRefTags unconditionally, unlike ConvertUsfmToUsfx).
            FinishUsfx(usfxPath, options, forceReadRefTags: true);
            return usfxPath;
        }

        /// <summary>
        /// USFM/SFM input is expected as a flat folder of .usfm or .sfm files (Paratext and other
        /// tools commonly export with a .sfm extension - the original Haiola engine's own
        /// SFConverter.ProcessFilespec even defaults its wildcard to "*.sfm"), so we look for the
        /// first folder under the input root (including the root itself) that directly contains
        /// files with either extension.
        /// </summary>
        static string FindUsfmDirectory(string input)
        {
            if (DirectoryHasUsfmFiles(input))
                return input;
            foreach (string dir in Directory.EnumerateDirectories(input, "*", SearchOption.AllDirectories))
            {
                if (DirectoryHasUsfmFiles(dir))
                    return dir;
            }
            return null;
        }

        static readonly string[] UsfmExtensions = { ".usfm", ".sfm" };

        static bool DirectoryHasUsfmFiles(string dir)
        {
            return EnumerateUsfmFiles(dir).Any();
        }

        /// <summary>
        /// Enumerates .usfm/.sfm files in a directory, matching extensions case-insensitively so
        /// uppercase-extension exports (.SFM, common from Windows/Paratext) are picked up even on
        /// case-sensitive volumes.
        /// </summary>
        static IEnumerable<string> EnumerateUsfmFiles(string dir)
        {
            return Directory.EnumerateFiles(dir, "*", SearchOption.TopDirectoryOnly)
                .Where(f => UsfmExtensions.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase));
        }

        /// <summary>
        /// Returns the path to the generated search/verseText.xml (needed by RunBrowserBible's
        /// search index), or null if extraction failed.
        /// </summary>
        static string RunSearchTextAndSql(string usfxPath, string output, string translationId, Options options)
        {
            string searchDir = Path.Combine(output, "search");
            string sqlDir = Path.Combine(output, "sql");
            string vplDir = Path.Combine(output, "vpl");
            string readAloudDir = Path.Combine(output, "readaloud");
            Directory.CreateDirectory(searchDir);
            ResetDirectory(sqlDir);
            ResetDirectory(vplDir);
            Directory.CreateDirectory(readAloudDir);

            string verseTextXml = Path.Combine(searchDir, "verseText.xml");
            ExtractSearchText est = new ExtractSearchText();
            est.projectOptions = options;
            Logit.WriteLine("Extracting verse text for SQL / plain text output.");
            if (!est.Filter(usfxPath, verseTextXml))
            {
                Logit.WriteError("Failed to extract verse text from " + usfxPath);
                return null;
            }
            est.WriteSearchSql(verseTextXml, translationId, Path.Combine(sqlDir, translationId + "_vpl.sql"));
            est.WriteSearchSql(Path.ChangeExtension(verseTextXml, ".lemma"), translationId, Path.Combine(sqlDir, translationId + "_lemma.sql"));
            Logit.WriteLine("Wrote " + Path.Combine(sqlDir, translationId + "_vpl.sql") + " and " + translationId + "_lemma.sql");

            est.WriteAudioScriptText(verseTextXml, readAloudDir, translationId);
            Logit.WriteLine("Wrote read-aloud scripts to " + readAloudDir);

            string vplTxtSource = Path.ChangeExtension(verseTextXml, ".vpltxt");
            File.Copy(vplTxtSource, Path.Combine(vplDir, translationId + "_vpl.txt"), true);
            File.Copy(verseTextXml, Path.Combine(vplDir, translationId + "_vpl.xml"), true);
            string bundledVplCss = Path.Combine(AppContext.BaseDirectory, "haiola.css");
            if (File.Exists(bundledVplCss))
                File.Copy(bundledVplCss, Path.Combine(vplDir, "haiola.css"), true);
            WriteVplAboutPage(vplDir, translationId);
            Logit.WriteLine("Wrote " + Path.Combine(vplDir, translationId + "_vpl.txt") + " (reference + verse per line plain text)");

            return verseTextXml;
        }

        static void WriteVplAboutPage(string vplDir, string translationId)
        {
            using (StreamWriter htm = new StreamWriter(Path.Combine(vplDir, translationId + "_about.htm")))
            {
                htm.WriteLine("<!DOCTYPE html>");
                htm.WriteLine("<html><head><meta charset=\"UTF-8\" />");
                htm.WriteLine("<link rel=\"stylesheet\" href=\"haiola.css\" type=\"text/css\" />");
                htm.WriteLine("<title>About " + translationId + "_vpl</title></head>");
                htm.WriteLine("<body class=\"mainDoc\">");
                htm.WriteLine("<p>This archive contains BIBLE TEXT ONLY. All formatting, paragraph breaks, notes, introductions, "
                    + "noncanonical section titles, etc., have been removed. The file ending \"_vpl.txt\" is plain text with one "
                    + "verse per line, prefixed by its book/chapter/verse reference, designed for import into Bible study programs. "
                    + "The file ending \"_vpl.xml\" contains the same information in XML format. The files in ../sql/ ending "
                    + "\"_vpl.sql\" and \"_lemma.sql\" contain the same information formatted as SQL data tables.</p>");
                htm.WriteLine("</body></html>");
            }
        }

        static void RunHtml(string usfxPath, string input, string output, Options options, string bookOrderPath)
        {
            string htmlDir = Path.Combine(output, "html");
            ResetDirectory(htmlDir);

            string cssName = options.customCssFileName;
            string bundledCss = Path.Combine(AppContext.BaseDirectory, cssName);
            if (File.Exists(bundledCss))
                File.Copy(bundledCss, Path.Combine(htmlDir, cssName), true);

            usfxToHtmlConverter toHtm = new usfxToHtmlConverter();
            toHtm.bookInfo.ReadPublicationOrder(bookOrderPath);
            toHtm.projectOptions = options;
            toHtm.preferredFont = options.fontFamily;
            toHtm.projectInputDir = input;
            toHtm.projectOutputDir = output;
            toHtm.customCssName = cssName;
            toHtm.textDirection = options.textDir;
            toHtm.stripManualNoteOrigins = options.stripNoteOrigin;
            toHtm.noteOriginFormat = options.xoFormat;
            toHtm.englishDescription = options.EnglishDescription;
            toHtm.fcbhId = options.fcbhId;
            toHtm.redistributable = options.redistributable;
            toHtm.xrefCall.SetMarkers(options.xrefCallers);
            toHtm.footNoteCall.SetMarkers(options.footNoteCallers);
            // Optional per-project cross-reference override file, same convention as Haiola's own
            // inputProjectDirectory/xref.xml. No-ops if not present.
            toHtm.MergeXref(Path.Combine(input, "xref.xml"));

            Logit.WriteLine("Generating HTML.");
            toHtm.ConvertUsfxToHtml(usfxPath, htmlDir,
                options.vernacularTitle,
                options.languageId,
                options.translationId,
                options.chapterLabel,
                options.psalmLabel,
                options.copyrightLink,
                options.homeLink,
                options.footerHtml,
                options.indexHtml,
                String.Empty,
                options.ignoreExtras,
                options.goText);
            Logit.WriteLine("Wrote HTML to " + htmlDir);
        }

        /// <summary>
        /// Generates the "browserBible" module: simple per-book/chapter HTML pages plus a JSON word
        /// search index and concordance/lemma SQL tables, for use with a BrowserBible-style reader
        /// shell (as opposed to html/, which is meant to be browsed directly).
        /// </summary>
        static void RunBrowserBible(string usfxPath, string verseTextXml, string input, string output, Options options, string bookOrderPath, string translationId)
        {
            string browserBibleDir = Path.Combine(output, "browserBible");
            string sqlDir = Path.Combine(output, "sql");
            ResetDirectory(browserBibleDir);
            Directory.CreateDirectory(sqlDir);

            string cssName = options.commonChars ? "latin.css" : options.customCssFileName;
            string bundledCss = Path.Combine(AppContext.BaseDirectory, cssName);
            if (File.Exists(bundledCss))
                File.Copy(bundledCss, Path.Combine(browserBibleDir, cssName), true);

            string sqlTranslationId = translationId.Replace("-", "_");

            usfx2BrowserBible toBB = new usfx2BrowserBible();
            toBB.bookInfo.ReadPublicationOrder(bookOrderPath);
            toBB.projectOptions = options;
            toBB.coverName = String.Empty;
            toBB.stripPictures = true;
            // Setting these makes ConvertUsfxToHtml itself stream an INSERT per verse (verse HTML
            // content keyed by canonical order) into sql/<id>_isvl.sql as it renders the pages -
            // this is a separate mechanism from CreateIndex's _conc.sql/_lemma.sql below.
            toBB.sqlTableName = sqlTranslationId + "_isvl";
            toBB.sqlFileName = Path.Combine(sqlDir, translationId + "_isvl.sql");
            // These are plain uninitialized (null-by-default) fields on the base class; the
            // browserBible subclass dereferences a couple of them directly (e.g. countryCode.Length),
            // so they need real values rather than being left null.
            toBB.country = options.country;
            toBB.countryCode = options.countryCode;
            toBB.numbers = String.Empty;
            toBB.fcbhDramaNt = String.Empty;
            toBB.fcbhDramaOt = String.Empty;
            toBB.fcbhAudioNt = String.Empty;
            toBB.fcbhAudioOt = String.Empty;
            toBB.fcbhPortion = String.Empty;
            toBB.preferredFont = options.commonChars ? "latin" : options.fontFamily;
            toBB.projectInputDir = input;
            toBB.projectOutputDir = output;
            toBB.customCssName = cssName;
            toBB.textDirection = options.textDir;
            toBB.englishDescription = options.EnglishDescription;
            toBB.fcbhId = options.fcbhId;
            toBB.redistributable = options.redistributable;
            toBB.xrefCall.SetMarkers(options.xrefCallers);
            toBB.footNoteCall.SetMarkers(options.footNoteCallers);
            toBB.MergeXref(Path.Combine(input, "xref.xml"));

            Logit.WriteLine("Generating browserBible module.");
            toBB.ConvertUsfxToHtml(usfxPath, browserBibleDir,
                options.vernacularTitle,
                options.languageId,
                options.translationId,
                options.chapterLabel,
                options.psalmLabel,
                options.copyrightLink,
                options.homeLink,
                options.footerHtml,
                options.indexHtml,
                String.Empty,
                options.ignoreExtras,
                options.goText);

            CreateIndex ci = new CreateIndex();
            ci.MakeJsonIndex(verseTextXml, Path.Combine(browserBibleDir, "index"), Path.Combine(sqlDir, sqlTranslationId + "_conc.sql"));
            ci.MakeLemmaIndex(Path.ChangeExtension(verseTextXml, ".lemma"), Path.Combine(browserBibleDir, "indexlemma"));
            Logit.WriteLine("Wrote browserBible module to " + browserBibleDir);
        }

        static void PrintUsage()
        {
            Console.Error.WriteLine(@"haiola-convert --input <dir> --output <dir> --language-id <code> [--translation-id <code>] [--book-order <file>]

  --input          Folder containing USFM/SFM (*.usfm or *.sfm) files, USX (*.usx) files, or a folder containing usfx.xml
  --output         Folder to write sql/, html/, vpl/, readaloud/, and browserBible/ output into
  --language-id    3+ letter language code (required)
  --translation-id Translation id (defaults to --language-id, must be 3+ characters)
  --book-order     Path to a bookorder.txt-style allowed-books list (defaults to the bundled one)
");
        }
    }
}
