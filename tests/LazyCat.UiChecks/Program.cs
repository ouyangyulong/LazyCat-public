using System.Diagnostics;
using System.IO.Compression;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using LazyCat;
using LazyCat.Controls;
using LazyCat.Core;
using LazyCat.Services;
using Avalonia.Media.Imaging;
using Avalonia.Media;
using Avalonia.VisualTree;
using Avalonia.Controls.Presenters;

internal static partial class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args is ["--windows-media" or "--windows-media-preview", var mediaArea])
        {
            WindowsMediaProbeApp.Preview = args[0] == "--windows-media-preview";
            WindowsMediaProbeApp.Fixture = Directory.CreateDirectory(Path.GetFullPath(mediaArea)).FullName;
            return AppBuilder.Configure<WindowsMediaProbeApp>().UsePlatformDetect().StartWithClassicDesktopLifetime(args);
        }
        if (args is ["--windows-cover-profile", var profileSource, var profileOutput, var profileLoads, var profilePass])
        {
            try
            {
                AppBuilder.Configure<App>().UsePlatformDetect().SetupWithoutStarting(); AvaloniaSynchronizationContext.InstallIfNeeded();
                ProfileWindowsCovers(profileSource, profileOutput, int.Parse(profileLoads), profilePass); return 0;
            }
            catch (Exception error) { Console.Error.WriteLine(error); return 1; }
        }
        if (args is ["--windows-cache-proof", var priorityCacheSource, var priorityCacheOutput])
        {
            try
            {
                AppBuilder.Configure<App>().UsePlatformDetect().SetupWithoutStarting(); AvaloniaSynchronizationContext.InstallIfNeeded();
                CheckWindowsCacheProof(Path.GetFullPath(priorityCacheSource), Directory.CreateDirectory(Path.GetFullPath(priorityCacheOutput)).FullName); return 0;
            }
            catch (Exception error) { Console.Error.WriteLine(error); return 1; }
        }
        if (args is ["--windows-cloud-native", var cloudFixture])
        {
            try
            {
                AppBuilder.Configure<App>().UsePlatformDetect().SetupWithoutStarting(); AvaloniaSynchronizationContext.InstallIfNeeded();
                CheckWindowsCloudNative(Directory.CreateDirectory(Path.GetFullPath(cloudFixture)).FullName); return 0;
            }
            catch (Exception error) { Console.Error.WriteLine(error); return 1; }
        }
        if (args is ["--windows-priority", var priorityFixture])
        {
            try
            {
                AppBuilder.Configure<App>().UsePlatformDetect().SetupWithoutStarting(); AvaloniaSynchronizationContext.InstallIfNeeded();
                CheckWindowsPriority(Directory.CreateDirectory(Path.GetFullPath(priorityFixture)).FullName); return 0;
            }
            catch (Exception error) { Console.Error.WriteLine(error); return 1; }
        }
        if (args is ["--fixed-page-strip", var stripOutput])
        {
            try
            {
                AppBuilder.Configure<App>().UsePlatformDetect().SetupWithoutStarting();
                AvaloniaSynchronizationContext.InstallIfNeeded();
                CheckFixedPageStrips(Directory.CreateDirectory(Path.GetFullPath(stripOutput)).FullName);
                return 0;
            }
            catch (Exception error) { Console.Error.WriteLine(error); return 1; }
        }
        if (args is ["--continuous-reading", var continuousOutput])
        {
            try
            {
                AppBuilder.Configure<App>().UsePlatformDetect().SetupWithoutStarting();
                AvaloniaSynchronizationContext.InstallIfNeeded();
                CheckContinuousText(Directory.CreateDirectory(Path.GetFullPath(continuousOutput)).FullName);
                return 0;
            }
            catch (Exception error) { Console.Error.WriteLine(error); return 1; }
        }
        if(args is ["--font-settings-checks",var fontOutput])
        {
            try{AppBuilder.Configure<App>().UsePlatformDetect().SetupWithoutStarting();AvaloniaSynchronizationContext.InstallIfNeeded();
                CheckFontSettings(Directory.CreateDirectory(Path.GetFullPath(fontOutput)).FullName);return 0;}
            catch(Exception error){Console.Error.WriteLine(error);return 1;}
        }
        if (args is ["--settings-focus-check", var focusOutput])
        {
            SettingsFocusCheckApp.Output = Directory.CreateDirectory(Path.GetFullPath(focusOutput)).FullName;
            return AppBuilder.Configure<SettingsFocusCheckApp>().UsePlatformDetect().StartWithClassicDesktopLifetime([]);
        }
        if (args is ["--readability-checks", var readabilityFixture])
        {
            try
            {
                Avalonia.Skia.SkiaPlatform.Initialize(); AvaloniaSynchronizationContext.InstallIfNeeded();
                CheckReadability(Directory.CreateDirectory(Path.GetFullPath(readabilityFixture)).FullName); return 0;
            }
            catch (Exception error) { Console.Error.WriteLine(error); return 1; }
        }
        if (args is ["--preview-speed-checks", var speedFixture])
        {
            try
            {
                Avalonia.Skia.SkiaPlatform.Initialize(); AvaloniaSynchronizationContext.InstallIfNeeded();
                CheckPreviewSpeed(Directory.CreateDirectory(Path.GetFullPath(speedFixture)).FullName); return 0;
            }
            catch (Exception error) { Console.Error.WriteLine(error); return 1; }
        }
        if (args is ["--preview-speed-probe", var speedSource, var speedOutput, var speedConcurrency, var speedPass, var speedBackend])
        {
            try
            {
                AppBuilder.Configure<App>().UsePlatformDetect().SetupWithoutStarting(); AvaloniaSynchronizationContext.InstallIfNeeded();
                ProbePreviewLoading(Path.GetFullPath(speedSource), Directory.CreateDirectory(Path.GetFullPath(speedOutput)).FullName,
                    int.Parse(speedConcurrency), speedPass, speedBackend == "decode", pixelSide: 512); return 0;
            }
            catch (Exception error) { Console.Error.WriteLine(error); return 1; }
        }
        if (args is ["--preview-isolation", var isolationFixture])
        {
            try
            {
                Avalonia.Skia.SkiaPlatform.Initialize(); AvaloniaSynchronizationContext.InstallIfNeeded();
                CheckPreviewIsolation(Directory.CreateDirectory(Path.GetFullPath(isolationFixture)).FullName); return 0;
            }
            catch (Exception error) { Console.Error.WriteLine(error); return 1; }
        }
        if (args is ["--large-zip-preview-probe", var largeZipPath, var largeZipOutput])
        {
            try
            {
                AppBuilder.Configure<App>().UsePlatformDetect().SetupWithoutStarting(); AvaloniaSynchronizationContext.InstallIfNeeded();
                ProbeLargeZipPreview(Path.GetFullPath(largeZipPath), Directory.CreateDirectory(Path.GetFullPath(largeZipOutput)).FullName); return 0;
            }
            catch (Exception error) { Console.Error.WriteLine(error); return 1; }
        }
        if (args is ["--preview-settings-snapshot", var settingsSnapshotOutput])
        {
            try
            {
                AppBuilder.Configure<App>().UsePlatformDetect().SetupWithoutStarting(); AvaloniaSynchronizationContext.InstallIfNeeded();
                var panel = new PreviewSettingsPanel();
                var preferences = PreviewCacheSettingsStore.ForCurrentUser().Load();
                panel.Initialize(ThumbnailSettingsStore.ForCurrentUser().LoadDimensions(), preferences, preferences.CacheDirectory ?? ThumbnailDiskCache.DefaultDirectory);
                var width = PreviewSettingsPanel.DialogWidth;
                var dialog = new Window { Title = "设置", Width = width, SizeToContent = SizeToContent.Height, CanResize = false,
                    Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto } };
                dialog.Show(); Pump(Task.Delay(80));
                var height = Math.Ceiling(panel.DesiredSize.Height);
                Layout(dialog, width, height);
                using var bitmap = new RenderTargetBitmap(new PixelSize(width, (int)height)); bitmap.Render(dialog);
                var output = Path.GetFullPath(settingsSnapshotOutput); Directory.CreateDirectory(Path.GetDirectoryName(output)!); bitmap.Save(output);
                foreach (var name in new[] { "PreviewSettingsLayout", "PreviewSettingsDivider", "PreviewSettingsOptions", "PreviewWidthChoice", "PreviewHeightChoice", "PreviewLoadChoices", "PreviewCapacityChoices", "PreviewLoads2", "PreviewLoads4", "PreviewLoads6", "PreviewLoads8", "PreviewCapacity256", "PreviewCapacity512", "PreviewCapacity1024", "PreviewCapacity2048", "PreviewCacheLocationChoice", "ClearPreviewCacheButton" })
                    Console.WriteLine($"{name}: {panel.FindControl<Control>(name)!.Bounds}");
                dialog.Close(); Console.WriteLine(output); return 0;
            }
            catch (Exception error) { Console.Error.WriteLine(error); return 1; }
        }
        if (args is ["--pdf-preview-return-probe", var pdfReturnSource, var pdfReturnOutput, var pdfReturnPass])
        {
            try
            {
                AppBuilder.Configure<App>().UsePlatformDetect().SetupWithoutStarting(); AvaloniaSynchronizationContext.InstallIfNeeded();
                ProbePdfPreviewReturn(Path.GetFullPath(pdfReturnSource), Directory.CreateDirectory(Path.GetFullPath(pdfReturnOutput)).FullName, pdfReturnPass); return 0;
            }
            catch (Exception error) { Console.Error.WriteLine(error); return 1; }
        }
        if (args is ["--preview-grid-probe", var previewGridSource, var previewGridOutput])
        {
            try
            {
                AppBuilder.Configure<App>().UsePlatformDetect().SetupWithoutStarting(); AvaloniaSynchronizationContext.InstallIfNeeded();
                ProbePreviewGrid(Path.GetFullPath(previewGridSource), Directory.CreateDirectory(Path.GetFullPath(previewGridOutput)).FullName); return 0;
            }
            catch (Exception error) { Console.Error.WriteLine(error); return 1; }
        }
        if (args is ["--preview-cache-ui", var previewDiskFixture])
        {
            try
            {
                AppBuilder.Configure<App>().UsePlatformDetect().SetupWithoutStarting(); AvaloniaSynchronizationContext.InstallIfNeeded();
                CheckPreviewDiskCache(Directory.CreateDirectory(Path.GetFullPath(previewDiskFixture)).FullName); return 0;
            }
            catch (Exception error) { Console.Error.WriteLine(error); return 1; }
        }
        if (args is ["--preview-cache-probe", var sourceDirectory, var cacheOutput, var loadCount, var cachePass])
        {
            try
            {
                AppBuilder.Configure<App>().UsePlatformDetect().SetupWithoutStarting(); AvaloniaSynchronizationContext.InstallIfNeeded();
                ProbePreviewLoading(Path.GetFullPath(sourceDirectory), Directory.CreateDirectory(Path.GetFullPath(cacheOutput)).FullName,
                    int.Parse(loadCount), cachePass); return 0;
            }
            catch (Exception error) { Console.Error.WriteLine(error); return 1; }
        }
        if (args is ["--bookmark-focus-native", var bookmarkFocusFixture])
        {
            BookmarkFocusCheckApp.Fixture = Directory.CreateDirectory(Path.GetFullPath(bookmarkFocusFixture)).FullName;
            return AppBuilder.Configure<BookmarkFocusCheckApp>().UsePlatformDetect().StartWithClassicDesktopLifetime(args);
        }
        if (args is ["--other-bookmark-associations", var otherAssociationFixture])
        {
            try
            {
                AppBuilder.Configure<App>().UsePlatformDetect().SetupWithoutStarting(); AvaloniaSynchronizationContext.InstallIfNeeded();
                CheckOtherBookmarkAssociations(Directory.CreateDirectory(Path.GetFullPath(otherAssociationFixture)).FullName);
                return 0;
            }
            catch (Exception error) { Console.Error.WriteLine(error); return 1; }
        }
        if (args.Length is 2 or 5 && args[0] == "--bookmark-association")
        {
            try
            {
                AppBuilder.Configure<App>().UsePlatformDetect().SetupWithoutStarting(); AvaloniaSynchronizationContext.InstallIfNeeded();
                CheckBookmarkAssociation(Directory.CreateDirectory(Path.GetFullPath(args[1])).FullName,
                    args.ElementAtOrDefault(2), args.ElementAtOrDefault(3), args.ElementAtOrDefault(4));
                return 0;
            }
            catch (Exception error) { Console.Error.WriteLine(error); return 1; }
        }
        if (args is ["--bookmark-manager", var managerFixture])
        {
            try
            {
                AppBuilder.Configure<App>().UsePlatformDetect().SetupWithoutStarting();
                AvaloniaSynchronizationContext.InstallIfNeeded();
                CheckBookmarkManager(Directory.CreateDirectory(Path.GetFullPath(managerFixture)).FullName);
                return 0;
            }
            catch (Exception error) { Console.Error.WriteLine(error); return 1; }
        }
        if(args is ["--pdf-bookmarks-ui", var pdfBookmarkFixture])
        {
            try
            {
                AppBuilder.Configure<App>().UsePlatformDetect().SetupWithoutStarting(); AvaloniaSynchronizationContext.InstallIfNeeded();
                CheckPdfBookmarksUi(Directory.CreateDirectory(Path.GetFullPath(pdfBookmarkFixture)).FullName); return 0;
            }
            catch(Exception error) { Console.Error.WriteLine(error); return 1; }
        }
        if(args is ["--selection-feedback", var selectionFixture])
        {
            try
            {
                AppBuilder.Configure<App>().UsePlatformDetect().SetupWithoutStarting(); AvaloniaSynchronizationContext.InstallIfNeeded();
                CheckSelectionFeedback(Directory.CreateDirectory(Path.GetFullPath(selectionFixture)).FullName); return 0;
            }
            catch(Exception error) { Console.Error.WriteLine(error); return 1; }
        }
        if(args is ["--global-layout-ui", var globalLayoutFixture])
        {
            try
            {
                AppBuilder.Configure<App>().UsePlatformDetect().SetupWithoutStarting(); AvaloniaSynchronizationContext.InstallIfNeeded();
                CheckGlobalLayout(Directory.CreateDirectory(Path.GetFullPath(globalLayoutFixture)).FullName); return 0;
            }
            catch(Exception error) { Console.Error.WriteLine(error); return 1; }
        }
        if(args is ["--sidebar-feedback", var sidebarFeedbackFixture])
        {
            try
            {
                AppBuilder.Configure<App>().UsePlatformDetect().SetupWithoutStarting(); AvaloniaSynchronizationContext.InstallIfNeeded();
                CheckSidebarFeedback(Directory.CreateDirectory(Path.GetFullPath(sidebarFeedbackFixture)).FullName); return 0;
            }
            catch(Exception error) { Console.Error.WriteLine(error); return 1; }
        }
        if(args is ["--sidebar-modes", var sidebarModesFixture])
        {
            try
            {
                AppBuilder.Configure<App>().UsePlatformDetect().SetupWithoutStarting(); AvaloniaSynchronizationContext.InstallIfNeeded();
                CheckSidebarModes(Directory.CreateDirectory(Path.GetFullPath(sidebarModesFixture)).FullName); return 0;
            }
            catch(Exception error) { Console.Error.WriteLine(error); return 1; }
        }
        if(args is ["--appearance-ui", var appearanceFixture])
        {
            try
            {
                AppBuilder.Configure<App>().UsePlatformDetect().SetupWithoutStarting(); AvaloniaSynchronizationContext.InstallIfNeeded();
                var area = Directory.CreateDirectory(Path.GetFullPath(appearanceFixture)).FullName;
                WritePropertyFixtures(area); CheckAppearance(area); return 0;
            }
            catch(Exception error) { Console.Error.WriteLine(error); return 1; }
        }
        if(args is ["--reader-controls-ui",var controlsFixture])
        {
            try
            {
                AppBuilder.Configure<App>().UsePlatformDetect().SetupWithoutStarting();AvaloniaSynchronizationContext.InstallIfNeeded();
                CheckReaderControls(Directory.CreateDirectory(Path.GetFullPath(controlsFixture)).FullName);return 0;
            }
            catch(Exception error){Console.Error.WriteLine(error);return 1;}
        }
        if(args is ["--text-vertical-ui",var verticalFixture])
        {
            try
            {
                AppBuilder.Configure<App>().UsePlatformDetect().SetupWithoutStarting();AvaloniaSynchronizationContext.InstallIfNeeded();
                CheckTextVertical(Directory.CreateDirectory(Path.GetFullPath(verticalFixture)).FullName);return 0;
            }
            catch(Exception error){Console.Error.WriteLine(error);return 1;}
        }
        if(args is ["--windows-media-navigation",var mediaFolder])
        {
            WindowsMediaProbeApp.Fixture=Directory.CreateDirectory(Path.GetFullPath(mediaFolder)).FullName;
            return AppBuilder.Configure<WindowsMediaProbeApp>().UsePlatformDetect().StartWithClassicDesktopLifetime([]);
        }
        if(args is ["--windows-media-covers",var coverFixture])
        {
            try{CheckWindowsMediaCovers(Directory.CreateDirectory(Path.GetFullPath(coverFixture)).FullName);return 0;}
            catch(Exception error){Console.Error.WriteLine(error);return 1;}
        }
        if (args is ["--p0-lifecycle-ui", var lifecycleFixture])
        {
            try
            {
                AppBuilder.Configure<App>().UsePlatformDetect().SetupWithoutStarting(); AvaloniaSynchronizationContext.InstallIfNeeded();
                var area = Directory.CreateDirectory(Path.GetFullPath(lifecycleFixture)).FullName;
                WritePropertyFixtures(area);
                CheckZipReading(area); CheckArchiveAdjacentNavigation(area); CheckTreePresentation(area);
                CheckOriginalTurnPresentation(area); CheckPageTurnAnimation(area); CheckPacedRapidTurns(area); CheckAtomicSpreadDisplay(area);
                return 0;
            }
            catch (Exception error) { Console.Error.WriteLine(error); return 1; }
        }
        if(args is ["--content-scheduling-ui",var schedulingFixture])
        {
            try
            {
                AppBuilder.Configure<App>().UsePlatformDetect().SetupWithoutStarting();AvaloniaSynchronizationContext.InstallIfNeeded();
                CheckGlobalContentScheduling(Directory.CreateDirectory(Path.GetFullPath(schedulingFixture)).FullName);return 0;
            }
            catch(Exception error){Console.Error.WriteLine(error);return 1;}
        }
        if(args.Length>=2 && args[0] is "--epub-ui" or "--epub-css-ui" or "--epub-font-scope" or "--epub-position-ui" or "--core-reuse-ui")
            return RunNativeEpubChecks(args);

        if(args is ["--text-byte-offsets-ui",var byteFixture])
        {
            try
            {
                AppBuilder.Configure<App>().UsePlatformDetect().SetupWithoutStarting();AvaloniaSynchronizationContext.InstallIfNeeded();
                CheckTextByteOffsets(Directory.CreateDirectory(Path.GetFullPath(byteFixture)).FullName);return 0;
            }
            catch(Exception error){Console.Error.WriteLine(error);return 1;}
        }

        if (args is ["--turn-cache-ui" or "--reading-cache-ui", var cacheFixture])
        {
            try
            {
                AppBuilder.Configure<App>().UsePlatformDetect().SetupWithoutStarting(); AvaloniaSynchronizationContext.InstallIfNeeded();
                var area = Directory.CreateDirectory(Path.GetFullPath(cacheFixture)).FullName;
                if (args[0] == "--reading-cache-ui")
                {
                    WritePropertyFixtures(area);
                    CheckReadingCache(area);
                }
                else CheckCachedTurn(area);
                return 0;
            }
            catch (Exception error) { Console.Error.WriteLine(error); return 1; }
        }




        if (args is ["--system-file-status", var statusFixture, var statusSample])
        {
            try
            {
                AppBuilder.Configure<App>().UsePlatformDetect().SetupWithoutStarting(); AvaloniaSynchronizationContext.InstallIfNeeded();
                CheckSystemFileStatus(Directory.CreateDirectory(Path.GetFullPath(statusFixture)).FullName, statusSample); return 0;
            }
            catch (Exception error) { Console.Error.WriteLine(error); return 1; }
        }
        if (args is ["--office-typography", var typographyFixture])
        {
            try
            {
                AppBuilder.Configure<App>().UsePlatformDetect().SetupWithoutStarting(); AvaloniaSynchronizationContext.InstallIfNeeded();
                CheckOfficeTypography(Directory.CreateDirectory(Path.GetFullPath(typographyFixture)).FullName); return 0;
            }
            catch (Exception error) { Console.Error.WriteLine(error); return 1; }
        }
        if (args is ["--readonly-contents", var readonlyContentsFixture])
        {
            try
            {
                AppBuilder.Configure<App>().UsePlatformDetect().SetupWithoutStarting(); AvaloniaSynchronizationContext.InstallIfNeeded();
                CheckReadOnlyContents(Directory.CreateDirectory(Path.GetFullPath(readonlyContentsFixture)).FullName); return 0;
            }
            catch (Exception error) { Console.Error.WriteLine(error); return 1; }
        }
        if (args is ["--media-native", var mediaFixture])
        {
            MediaProbeApp.Fixture = Directory.CreateDirectory(Path.GetFullPath(mediaFixture)).FullName;
            return AppBuilder.Configure<MediaProbeApp>().UsePlatformDetect().StartWithClassicDesktopLifetime(args);
        }
        if (args is ["--video-native", var videoFixture])
        {
            VideoProbeApp.Fixture = Directory.CreateDirectory(Path.GetFullPath(videoFixture)).FullName;
            return AppBuilder.Configure<VideoProbeApp>().UsePlatformDetect().StartWithClassicDesktopLifetime(args);
        }
        if (args is ["--removed-commands-ui", var pdfTextFixture])
        {
            try
            {
                AppBuilder.Configure<App>().UsePlatformDetect().SetupWithoutStarting(); AvaloniaSynchronizationContext.InstallIfNeeded();
                CheckRemovedPdfCommands(Directory.CreateDirectory(Path.GetFullPath(pdfTextFixture)).FullName); return 0;
            }
            catch (Exception error) { Console.Error.WriteLine(error); return 1; }
        }
        if (args is ["--page-text-selection-ui", var pageTextFixture])
        {
            try
            {
                AppBuilder.Configure<App>().UsePlatformDetect().SetupWithoutStarting(); AvaloniaSynchronizationContext.InstallIfNeeded();
                CheckPageTextSelection(Directory.CreateDirectory(Path.GetFullPath(pageTextFixture)).FullName); return 0;
            }
            catch (Exception error) { Console.Error.WriteLine(error); return 1; }
        }
        if (args is ["--quicklook-native", var quickLookFixture])
        {
            QuickLookProbeApp.Fixture = Path.GetFullPath(quickLookFixture);
            return AppBuilder.Configure<QuickLookProbeApp>().UsePlatformDetect().StartWithClassicDesktopLifetime(args);
        }
        if (args is ["--system-integration", var systemFixture])
        {
            try { CheckMacIntegration(Path.GetFullPath(systemFixture)); return 0; }
            catch (Exception error) { Console.Error.WriteLine(error); return 1; }
        }
        if (args is ["--thumbnails"])
        {
            try { CheckMacThumbnails(); return 0; }
            catch (Exception error) { Console.Error.WriteLine(error); return 1; }
        }
        if (args is ["--vector-thumbnails", var vectorFixture, .. var vectorSamples])
        {
            try
            {
                AppBuilder.Configure<App>().UsePlatformDetect().SetupWithoutStarting(); AvaloniaSynchronizationContext.InstallIfNeeded();
                CheckVectorThumbnails(Directory.CreateDirectory(Path.GetFullPath(vectorFixture)).FullName, vectorSamples);
                return 0;
            }
            catch (Exception error) { Console.Error.WriteLine(error); return 1; }
        }
        if (args is ["--special-thumbnails", var specialFixture, .. var specialSamples])
        {
            try
            {
                AppBuilder.Configure<App>().UsePlatformDetect().SetupWithoutStarting(); AvaloniaSynchronizationContext.InstallIfNeeded();
                CheckSpecialThumbnails(Directory.CreateDirectory(Path.GetFullPath(specialFixture)).FullName, specialSamples);
                return 0;
            }
            catch (Exception error) { Console.Error.WriteLine(error); return 1; }
        }
        if (args is ["--docx-contents-ui", var docxFixture, var docxSource])
        {
            try
            {
                AppBuilder.Configure<App>().UsePlatformDetect().SetupWithoutStarting(); AvaloniaSynchronizationContext.InstallIfNeeded();
                CheckDocxContents(Directory.CreateDirectory(Path.GetFullPath(docxFixture)).FullName, docxSource); return 0;
            }
            catch (Exception error) { Console.Error.WriteLine(error); return 1; }
        }
        if (args is ["--sidebar-resize-ui", var resizeFixture])
        {
            try
            {
                AppBuilder.Configure<App>().UsePlatformDetect().SetupWithoutStarting(); AvaloniaSynchronizationContext.InstallIfNeeded();
                CheckSidebarReadingResize(Directory.CreateDirectory(Path.GetFullPath(resizeFixture)).FullName); return 0;
            }
            catch (Exception error) { Console.Error.WriteLine(error); return 1; }
        }
        if (args is ["--pdf-contents-ui", var contentsFixture, var contentsPdf, var contentsReference])
        {
            try
            {
                AppBuilder.Configure<App>().UsePlatformDetect().SetupWithoutStarting(); AvaloniaSynchronizationContext.InstallIfNeeded();
                CheckPdfContentsUi(Directory.CreateDirectory(Path.GetFullPath(contentsFixture)).FullName, contentsPdf, contentsReference); return 0;
            }
            catch (Exception error) { Console.Error.WriteLine(error); return 1; }
        }
        if (args is ["--sidebar-framework", var sidebarFixture])
        {
            try
            {
                AppBuilder.Configure<App>().UsePlatformDetect().SetupWithoutStarting(); AvaloniaSynchronizationContext.InstallIfNeeded();
                CheckSidebarFramework(Directory.CreateDirectory(Path.GetFullPath(sidebarFixture)).FullName); return 0;
            }
            catch (Exception error) { Console.Error.WriteLine(error); return 1; }
        }
        if (args is ["--background-worker-denial", var workerPlaceholder])
        {
            BackgroundFileRead.DenyWorkerHydration();
            return Task.Run(() =>
            {
                try { using var stream = File.OpenRead(workerPlaceholder); _ = stream.ReadByte(); return 1; }
                catch (IOException)
                {
                    Console.WriteLine($"denied={MacFileSystem.IsDataLess(workerPlaceholder)};policy={getiopolicy_np(3, 0)}");
                    return 0;
                }
            }).GetAwaiter().GetResult();
        }
        if (args is ["--background-read-boundaries", var backgroundArea, var realPlaceholder])
        {
            try
            {
                AppBuilder.Configure<App>().UsePlatformDetect().SetupWithoutStarting(); AvaloniaSynchronizationContext.InstallIfNeeded();
                CheckBackgroundReadBoundaries(Directory.CreateDirectory(Path.GetFullPath(backgroundArea)).FullName, realPlaceholder); return 0;
            }
            catch (Exception error) { Console.Error.WriteLine(error); return 1; }
        }
        if (args is ["--finder-metadata", var metadataArea, var metadataTarget] && OperatingSystem.IsMacOS())
        {
            FinderTransferProbe.Fixture = Directory.CreateDirectory(Path.GetFullPath(metadataArea)).FullName;
            FinderTransferProbe.TargetRoot = Directory.CreateDirectory(Path.GetFullPath(metadataTarget)).FullName;
            FinderTransferProbe.MetadataProbe = true;
            return AppBuilder.Configure<FinderTransferProbe>().UsePlatformDetect().StartWithClassicDesktopLifetime([]);
        }
        if (args is ["--spotlight-fixture", var outputMode, var outputPid]) return EmitSpotlightFixture(outputMode, outputPid);
        if (args is ["--spotlight-bounds", var spotlightArea])
        {
            try { CheckSpotlightBounds(Directory.CreateDirectory(Path.GetFullPath(spotlightArea)).FullName); return 0; }
            catch (Exception error) { Console.Error.WriteLine(error); return 1; }
        }
        if (args is ["--mac-icon-performance", var iconArea, var iconLabel])
        {
            try
            {
                AppBuilder.Configure<App>().UsePlatformDetect().SetupWithoutStarting(); AvaloniaSynchronizationContext.InstallIfNeeded();
                CheckMacIconPerformance(Directory.CreateDirectory(Path.GetFullPath(iconArea)).FullName, iconLabel); return 0;
            }
            catch (Exception error) { Console.Error.WriteLine(error); return 1; }
        }
        if (args is ["--finder-permission"] && OperatingSystem.IsMacOS())
        {
            FinderTransferProbe.PermissionOnly = true;
            return AppBuilder.Configure<FinderTransferProbe>().UsePlatformDetect().StartWithClassicDesktopLifetime([]);
        }
        if (args.Length is 2 or 3 && args[0] == "--finder-native-transfers" && OperatingSystem.IsMacOS())
        {
            FinderTransferProbe.Fixture = Directory.CreateDirectory(Path.GetFullPath(args[1])).FullName;
            if (args.Length == 3) FinderTransferProbe.TargetRoot = Directory.CreateDirectory(Path.GetFullPath(args[2])).FullName;
            return AppBuilder.Configure<FinderTransferProbe>().UsePlatformDetect().StartWithClassicDesktopLifetime([]);
        }
        if (args is ["--finder-native-cancel", var cancelArea, var finderTarget, var finderAction] && OperatingSystem.IsMacOS())
        {
            FinderTransferProbe.Fixture = Directory.CreateDirectory(Path.GetFullPath(cancelArea)).FullName;
            FinderTransferProbe.TargetRoot = Directory.CreateDirectory(Path.GetFullPath(finderTarget)).FullName;
            FinderTransferProbe.CancelProbe = true; FinderTransferProbe.MoveProbe = finderAction == "move";
            return AppBuilder.Configure<FinderTransferProbe>().UsePlatformDetect().StartWithClassicDesktopLifetime([]);
        }
        if (args is ["--finder-native-conflict", var conflictArea] && OperatingSystem.IsMacOS())
        {
            FinderTransferProbe.Fixture = Directory.CreateDirectory(Path.GetFullPath(conflictArea)).FullName;
            FinderTransferProbe.ConflictProbe = true;
            return AppBuilder.Configure<FinderTransferProbe>().UsePlatformDetect().StartWithClassicDesktopLifetime([]);
        }
        if (args is ["--tree-icons-ui", var treeIconFixture])
        {
            try
            {
                AppBuilder.Configure<App>().UsePlatformDetect().SetupWithoutStarting(); AvaloniaSynchronizationContext.InstallIfNeeded();
                CheckTreeIconRequests(Directory.CreateDirectory(Path.GetFullPath(treeIconFixture)).FullName); return 0;
            }
            catch (Exception error) { Console.Error.WriteLine(error); return 1; }
        }
        if (OperatingSystem.IsMacOS() && args is ["--mac-worker-busy"])
        {
            InstallMacParentGuard(int.Parse(Environment.GetEnvironmentVariable("LAZYCAT_WORKER_PARENT_PID")!));
            Console.WriteLine("ready"); Console.Out.Flush();
            Thread.Sleep(Timeout.Infinite); return 0;
        }
        if (OperatingSystem.IsMacOS() && args is ["--mac-worker-owner", var macWorkerMode, var macWorkerArea])
            return RunMacWorkerOwner(macWorkerMode, macWorkerArea);
        if (args is ["--mac-worker-lifetime", var fixture])
        {
            try { CheckMacWorkerLifetime(Directory.CreateDirectory(Path.GetFullPath(fixture)).FullName); return 0; }
            catch (Exception error) { Console.Error.WriteLine(error); return 1; }
        }
        if (args.Length == 2 && args[0] == "--resource-endurance")
        {
            try
            {
                AppBuilder.Configure<App>().UsePlatformDetect().SetupWithoutStarting(); AvaloniaSynchronizationContext.InstallIfNeeded();
                CheckResourceEndurance(Directory.CreateDirectory(Path.GetFullPath(args[1])).FullName); return 0;
            }
            catch (Exception error) { Console.Error.WriteLine(error); return 1; }
        }
        if (args.Length == 3 && args[0] == "--direct-shell-probe" && OperatingSystem.IsWindows())
        {
            try { ProbeDirectShell(Path.GetFullPath(args[1]), args[2] == "move"); return 0; }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        }
        if (args.Length == 2 && args[0] == "--transfer-large-probe")
        {
            try { CheckLargeNativeTransfers(Path.GetFullPath(args[1])); return 0; }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        }
        if (args.Length == 1 && args[0] == "--job-stubborn-worker")
        { Console.WriteLine("ready"); Console.Out.Flush(); Thread.Sleep(Timeout.Infinite); return 0; }
        if (args.Length == 1 && args[0] == "--job-owner-probe") return RunJobOwnerProbe();
        if (args.Length == 1 && args[0] == "--worker-lifetime")
        {
            try { CheckWindowsWorkerLifetime(); return 0; }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        }
        if (args.Length == 2 && args[0] == "--statusbar-ui")
        {
            try
            {
                AppBuilder.Configure<App>().UsePlatformDetect().SetupWithoutStarting(); AvaloniaSynchronizationContext.InstallIfNeeded();
                CheckMergedStatusBar(Directory.CreateDirectory(Path.GetFullPath(args[1])).FullName); return 0;
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        }
        if (args.Length == 2 && args[0] is "--p2-resource-regression" or "--p2-ui")
        {
            try
            {
                var area = Directory.CreateDirectory(Path.GetFullPath(args[1])).FullName;
                if (args[0] == "--p2-ui")
                {
                    AppBuilder.Configure<App>().UsePlatformDetect().SetupWithoutStarting(); AvaloniaSynchronizationContext.InstallIfNeeded();
                    CheckP2PropertiesAndSheets(area);
                }
                else
                {
                    Avalonia.Skia.SkiaPlatform.Initialize(); AvaloniaSynchronizationContext.InstallIfNeeded();
                    CheckP2ArchivePriority(area); CheckP2AnimationVersions(area); CheckP2OfficeVersions(area);
                }
                return 0;
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        }
        if (args.Length == 3 && args[0] == "--reader-picker-native")
        {
            PickerProbeApp.FilePath = Path.GetFullPath(args[1]); PickerProbeApp.Output = Directory.CreateDirectory(Path.GetFullPath(args[2])).FullName;
            return AppBuilder.Configure<PickerProbeApp>().UsePlatformDetect().StartWithClassicDesktopLifetime([]);
        }
        if (args.Length == 3 && args[0] == "--reader-bug-probe")
        {
            try
            {
                AppBuilder.Configure<App>().UsePlatformDetect().SetupWithoutStarting(); AvaloniaSynchronizationContext.InstallIfNeeded();
                ProbeReaderBugs(Path.GetFullPath(args[1]), Directory.CreateDirectory(Path.GetFullPath(args[2])).FullName); return 0;
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        }
        if(args.Length is 2 or 3&&args[0]=="--text-page-numbers-ui")
        {
            try
            {
                AppBuilder.Configure<App>().UsePlatformDetect().SetupWithoutStarting();AvaloniaSynchronizationContext.InstallIfNeeded();
                CheckTextPageNumbers(Directory.CreateDirectory(Path.GetFullPath(args[1])).FullName,args.Length==3?args[2]:null);return 0;
            }
            catch(Exception error){Console.Error.WriteLine(error);return 1;}
        }
        if (args.Length is 2 or 3&&args[0]=="--text-bookmarks-ui")
        {
            try
            {
                AppBuilder.Configure<App>().UsePlatformDetect().SetupWithoutStarting();AvaloniaSynchronizationContext.InstallIfNeeded();
                CheckTextBookmarks(Directory.CreateDirectory(Path.GetFullPath(args[1])).FullName,args.Length==3?args[2]:null);return 0;
            }
            catch(Exception error){Console.Error.WriteLine(error);return 1;}
        }
        if (args is ["--reader-viewport-ui", var viewportFixture])
        {
            try
            {
                AppBuilder.Configure<App>().UsePlatformDetect().SetupWithoutStarting(); AvaloniaSynchronizationContext.InstallIfNeeded();
                CheckReaderViewport(Directory.CreateDirectory(Path.GetFullPath(viewportFixture)).FullName);return 0;
            }
            catch(Exception error){Console.Error.WriteLine(error);return 1;}
        }
        if (args.Length is 2 or 3 && args[0] == "--text-pages-ui")
        {
            try
            {
                AppBuilder.Configure<App>().UsePlatformDetect().SetupWithoutStarting(); AvaloniaSynchronizationContext.InstallIfNeeded();
                CheckTextPagination(Directory.CreateDirectory(Path.GetFullPath(args[1])).FullName,args.Length==3?args[2]:null);return 0;
            }
            catch(Exception error){Console.Error.WriteLine(error);return 1;}
        }
        if (args.Length == 2 && args[0] == "--text-ui")
        {
            try
            {
                AppBuilder.Configure<App>().UsePlatformDetect().SetupWithoutStarting(); AvaloniaSynchronizationContext.InstallIfNeeded();
                CheckTextReader(Directory.CreateDirectory(Path.GetFullPath(args[1])).FullName); return 0;
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        }
        if (args.Length == 3 && args[0] is "--pdf-scroll-probe" or "--document-scroll-probe")
        {
            try
            {
                AppBuilder.Configure<App>().UsePlatformDetect().SetupWithoutStarting(); AvaloniaSynchronizationContext.InstallIfNeeded();
                ProbePdfDirectoryScroll(Path.GetFullPath(args[1]), Directory.CreateDirectory(Path.GetFullPath(args[2])).FullName); return 0;
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        }
        if (args.Length == 3 && args[0] == "--pdf-directory-probe")
        {
            try
            {
                AppBuilder.Configure<App>().UsePlatformDetect().SetupWithoutStarting(); AvaloniaSynchronizationContext.InstallIfNeeded();
                ProbePdfDirectory(Path.GetFullPath(args[1]), Directory.CreateDirectory(Path.GetFullPath(args[2])).FullName); return 0;
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        }
        if (args.Length == 4 && args[0] is "--pdf-direct-open-probe" or "--pdf-file-probe" or "--pdf-file-ui-probe" or "--pdf-file-double-probe" or "--pdf-cancel-probe"
            or "--document-file-probe" or "--document-file-ui-probe" or "--document-file-double-probe")
        {
            try
            {
                AppBuilder.Configure<App>().UsePlatformDetect().SetupWithoutStarting(); AvaloniaSynchronizationContext.InstallIfNeeded();
                var output = Directory.CreateDirectory(Path.GetFullPath(args[2])).FullName;
                if (args[0] == "--pdf-direct-open-probe") ProbePdfReading(Path.GetFullPath(args[1]), output, args[3], directOpen: true);
                else if (args[0] is "--pdf-file-ui-probe" or "--document-file-ui-probe") ProbePdfReading(Path.GetFullPath(args[1]), output, args[3]);
                else if (args[0] is "--pdf-file-double-probe" or "--document-file-double-probe") ProbePdfReading(Path.GetFullPath(args[1]), output, args[3], doublePage: true);
                else if (args[0] == "--pdf-cancel-probe") ProbePdfCancellation(Path.GetFullPath(args[1]), args[3]);
                else ProbePdfFile(Path.GetFullPath(args[1]), output, args[3]);
                return 0;
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        }
        if (args.Length == 2 && args[0] == "--resources-ui")
        {
            try
            {
                AppBuilder.Configure<App>().UsePlatformDetect().SetupWithoutStarting(); AvaloniaSynchronizationContext.InstallIfNeeded();
                CheckResources(Directory.CreateDirectory(Path.GetFullPath(args[1])).FullName); return 0;
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        }
        if (args.Length == 3 && args[0] == "--archive-contention-probe")
        {
            try
            {
                Avalonia.Skia.SkiaPlatform.Initialize(); AvaloniaSynchronizationContext.InstallIfNeeded();
                ProbeArchiveContention(Path.GetFullPath(args[1]), Directory.CreateDirectory(Path.GetFullPath(args[2])).FullName); return 0;
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        }
        if (args.Length == 2 && args[0] == "--archive-regression")
        {
            try
            {
                Avalonia.Skia.SkiaPlatform.Initialize(); AvaloniaSynchronizationContext.InstallIfNeeded();
                var area = Directory.CreateDirectory(Path.GetFullPath(args[1])).FullName;
                CheckArchiveScheduling(area); CheckReadingSourceChanges(area); CheckStaleThumbnails(area);
                File.Copy(SchedulingImage(area), Path.Combine(area, "dimensions.bmp"), true);
                CheckLargeDecodeCoordination(area); CheckForegroundImagePriority(); CheckLargePdfResources(area); return 0;
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        }
        if (args.Length == 2 && args[0] == "--p1-resource-regression")
        {
            try
            {
                Avalonia.Skia.SkiaPlatform.Initialize(); AvaloniaSynchronizationContext.InstallIfNeeded();
                var area = Directory.CreateDirectory(Path.GetFullPath(args[1])).FullName;
                CheckPropertyArchiveIsolation(area); CheckPdfAsyncCleanup(area); CheckArchiveScheduling(area);
                var recovery = Directory.CreateDirectory(Path.Combine(area, "recovery")).FullName;
                CheckPdfWorkerRecovery(SchedulingPdf(recovery, 3)); CheckPdfPasswordSession(area);
                CheckWindowsWorkerLifetime(); CheckWorkerExit();
                return 0;
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        }
        if (args.Length == 2 && args[0] == "--office-resource-regression")
        {
            try
            {
                Avalonia.Skia.SkiaPlatform.Initialize(); AvaloniaSynchronizationContext.InstallIfNeeded();
                CheckOfficeResourceBounds(Directory.CreateDirectory(Path.GetFullPath(args[1])).FullName); return 0;
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        }
        if (args.Length == 2 && args[0] == "--archive-scheduling-ui")
        {
            try
            {
                Avalonia.Skia.SkiaPlatform.Initialize(); AvaloniaSynchronizationContext.InstallIfNeeded();
                CheckArchiveScheduling(Directory.CreateDirectory(Path.GetFullPath(args[1])).FullName); return 0;
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        }
        if (args.Length == 2 && args[0] == "--archive-load-probe")
        {
            try
            {
                Avalonia.Skia.SkiaPlatform.Initialize(); AvaloniaSynchronizationContext.InstallIfNeeded();
                ProbeArchiveLoad(Path.GetFullPath(args[1])); return 0;
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        }
        if (args.Length == 2 && args[0] == "--pdf-opening-ui")
        {
            try
            {
                AppBuilder.Configure<App>().UsePlatformDetect().SetupWithoutStarting(); AvaloniaSynchronizationContext.InstallIfNeeded();
                CheckPdfOpening(Directory.CreateDirectory(Path.GetFullPath(args[1])).FullName); return 0;
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        }
        if (args.Length == 2 && args[0] == "--pdf-ui")
        {
            try
            {
                AppBuilder.Configure<App>().UsePlatformDetect().SetupWithoutStarting(); AvaloniaSynchronizationContext.InstallIfNeeded();
                CheckPdf(Directory.CreateDirectory(Path.GetFullPath(args[1])).FullName); return 0;
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        }
        if (args.Length == 2 && args[0] == "--office-memory")
        {
            try
            {
                AppBuilder.Configure<App>().UsePlatformDetect().SetupWithoutStarting(); AvaloniaSynchronizationContext.InstallIfNeeded();
                CheckOfficeMemory(Path.GetFullPath(args[1])); return 0;
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        }
        if (args.Length == 2 && args[0] == "--office-ui")
        {
            try
            {
                AppBuilder.Configure<App>().UsePlatformDetect().SetupWithoutStarting(); AvaloniaSynchronizationContext.InstallIfNeeded();
                CheckOffice(Directory.CreateDirectory(Path.GetFullPath(args[1])).FullName); return 0;
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        }
        if (args.Length == 2 && args[0] == "--windows-native-ask-ui")
        {
            try
            {
                AppBuilder.Configure<App>().UsePlatformDetect().SetupWithoutStarting(); AvaloniaSynchronizationContext.InstallIfNeeded();
                CheckWindowsNativeExtractionAsk(Directory.CreateDirectory(Path.GetFullPath(args[1])).FullName); return 0;
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        }
        if (args.Length == 2 && args[0] == "--windows-system-extraction-ui")
        {
            try
            {
                AppBuilder.Configure<App>().UsePlatformDetect().SetupWithoutStarting(); AvaloniaSynchronizationContext.InstallIfNeeded();
                CheckWindowsSystemExtraction(Directory.CreateDirectory(Path.GetFullPath(args[1])).FullName); return 0;
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        }
        if (args.Length == 3 && args[0] == "--system-extraction-exit-worker") return SystemExtractionExitWorker(args[1], args[2]);
        if (args.Length == 2 && args[0] == "--system-extraction-ui")
        {
            try
            {
                AppBuilder.Configure<App>().UsePlatformDetect().SetupWithoutStarting(); AvaloniaSynchronizationContext.InstallIfNeeded();
                CheckSystemExtraction(Directory.CreateDirectory(Path.GetFullPath(args[1])).FullName); return 0;
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        }
        if (args.Length == 2 && args[0] == "--cloud-refresh-ui")
        {
            try
            {
                AppBuilder.Configure<App>().UsePlatformDetect().SetupWithoutStarting(); AvaloniaSynchronizationContext.InstallIfNeeded();
                CheckCloudRefresh(Directory.CreateDirectory(Path.GetFullPath(args[1])).FullName); return 0;
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        }
        if (args.Length == 2 && args[0] == "--jpeg-xr-ui")
        {
            try
            {
                AppBuilder.Configure<App>().UsePlatformDetect().SetupWithoutStarting(); AvaloniaSynchronizationContext.InstallIfNeeded();
                CheckJpegXr(Directory.CreateDirectory(Path.GetFullPath(args[1])).FullName); return 0;
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        }
        if (args.Length == 2 && args[0] == "--transfers-ui")
        {
            try
            {
                AppBuilder.Configure<App>().UsePlatformDetect().SetupWithoutStarting(); AvaloniaSynchronizationContext.InstallIfNeeded();
                CheckTransfers(Directory.CreateDirectory(Path.GetFullPath(args[1])).FullName); return 0;
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        }
        if (args.Length == 2 && args[0] == "--mixed-pages-ui")
        {
            try
            {
                AppBuilder.Configure<App>().UsePlatformDetect().SetupWithoutStarting(); AvaloniaSynchronizationContext.InstallIfNeeded();
                CheckMixedPages(Directory.CreateDirectory(Path.GetFullPath(args[1])).FullName); return 0;
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        }
        if (args.Length == 3 && args[0] == "--animation-performance")
        {
            try
            {
                AppBuilder.Configure<App>().UsePlatformDetect().SetupWithoutStarting(); AvaloniaSynchronizationContext.InstallIfNeeded();
                CheckAnimationPerformance(Directory.CreateDirectory(Path.GetFullPath(args[1])).FullName, Path.GetFullPath(args[2])); return 0;
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        }
        if (args.Length == 2 && args[0] is "--animations" or "--animations-ui" or "--animations-headless")
        {
            try
            {
                if (args[0] == "--animations-headless") Avalonia.Skia.SkiaPlatform.Initialize();
                else AppBuilder.Configure<App>().UsePlatformDetect().SetupWithoutStarting();
                AvaloniaSynchronizationContext.InstallIfNeeded();
                CheckAnimations(Directory.CreateDirectory(Path.GetFullPath(args[1])).FullName, args[0].EndsWith("-ui", StringComparison.Ordinal)); return 0;
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        }
        if (args.Length == 2 && args[0] == "--special-images")
        {
            try
            {
                AppBuilder.Configure<App>().UsePlatformDetect().SetupWithoutStarting(); AvaloniaSynchronizationContext.InstallIfNeeded();
                CheckSpecialImages(Directory.CreateDirectory(Path.GetFullPath(args[1])).FullName); return 0;
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        }
        if (args.Length == 2 && args[0] is "--rar-encryption-ui" or "--rar-encryption-native")
        {
            try
            {
                AppBuilder.Configure<App>().UsePlatformDetect().SetupWithoutStarting(); AvaloniaSynchronizationContext.InstallIfNeeded();
                CheckRarEncryption(Directory.CreateDirectory(Path.GetFullPath(args[1])).FullName, args[0].EndsWith("native", StringComparison.Ordinal)); return 0;
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        }
        if (args.Length == 2 && args[0] is "--winrar-extraction-ui" or "--winrar-extraction-native")
        {
            try
            {
                AppBuilder.Configure<App>().UsePlatformDetect().SetupWithoutStarting(); AvaloniaSynchronizationContext.InstallIfNeeded();
                CheckWinRarExtraction(Directory.CreateDirectory(Path.GetFullPath(args[1])).FullName, args[0].EndsWith("native", StringComparison.Ordinal)); return 0;
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        }
        if (args.Length == 2 && args[0] == "--tar-ui")
        {
            try
            {
                AppBuilder.Configure<App>().UsePlatformDetect().SetupWithoutStarting(); AvaloniaSynchronizationContext.InstallIfNeeded();
                CheckTar(Directory.CreateDirectory(Path.GetFullPath(args[1])).FullName); return 0;
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        }
        if (args.Length == 2 && args[0] == "--reading-protection-ui")
        {
            try
            {
                AppBuilder.Configure<App>().UsePlatformDetect().SetupWithoutStarting(); AvaloniaSynchronizationContext.InstallIfNeeded();
                CheckReadingProtection(Directory.CreateDirectory(Path.GetFullPath(args[1])).FullName); return 0;
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        }
        if (args.Length == 4 && args[0] == "--display-fallback-real")
        {
            try
            {
                AppBuilder.Configure<App>().UsePlatformDetect().SetupWithoutStarting(); AvaloniaSynchronizationContext.InstallIfNeeded();
                CheckRealDisplayFallback(Directory.CreateDirectory(Path.GetFullPath(args[1])).FullName, args[2], args[3]); return 0;
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        }
        if (args.Length == 2 && args[0] == "--display-fallback-ui")
        {
            try
            {
                AppBuilder.Configure<App>().UsePlatformDetect().SetupWithoutStarting(); AvaloniaSynchronizationContext.InstallIfNeeded();
                CheckDisplayFallback(Directory.CreateDirectory(Path.GetFullPath(args[1])).FullName); return 0;
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        }
        if (args.Length is 2 or 3 && args[0] == "--rar-sevenzip-ui")
        {
            try
            {
                AppBuilder.Configure<App>().UsePlatformDetect().SetupWithoutStarting(); AvaloniaSynchronizationContext.InstallIfNeeded();
                CheckRarSevenZip(Directory.CreateDirectory(Path.GetFullPath(args[1])).FullName, args.Length == 3 ? Path.GetFullPath(args[2]) : null); return 0;
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        }
        if (args.Length == 2 && args[0] == "--zip-reading-ui")
        {
            try
            {
                AppBuilder.Configure<App>().UsePlatformDetect().SetupWithoutStarting(); AvaloniaSynchronizationContext.InstallIfNeeded();
                var area = Directory.CreateDirectory(Path.GetFullPath(args[1])).FullName;
                using var pixels = new SkiaSharp.SKBitmap(2, 3);
                using var data = pixels.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
                File.WriteAllBytes(Path.Combine(area, "dimensions.bmp"), data.ToArray());
                CheckZipReading(area); return 0;
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        }
        if (args.Length == 2 && args[0] == "--archive-placeholders-ui")
        {
            try
            {
                AppBuilder.Configure<App>().UsePlatformDetect().SetupWithoutStarting(); AvaloniaSynchronizationContext.InstallIfNeeded();
                CheckArchivePlaceholders(Directory.CreateDirectory(Path.GetFullPath(args[1])).FullName); return 0;
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        }
        if (args is ["--hold-archive-test-file", var archiveToHold, var shareMode])
        {
            using var held = File.Open(archiveToHold, FileMode.Open, FileAccess.Read, Enum.Parse<FileShare>(shareMode));
            Console.WriteLine("ready");
            Console.ReadLine();
            return 0;
        }
        if (args is ["--archive-delete-probe-lock", var probeLockOutput])
        {
            try
            {
                AppBuilder.Configure<App>().UsePlatformDetect().SetupWithoutStarting(); AvaloniaSynchronizationContext.InstallIfNeeded();
                CheckArchiveDeleteDuringExtractionProbe(Directory.CreateDirectory(Path.GetFullPath(probeLockOutput)).FullName);
                return 0;
            }
            catch (Exception error) { Console.Error.WriteLine(error); return 1; }
        }
        if (args is ["--zip-member-deletion", var deletionOutput])
        {
            try
            {
                AppBuilder.Configure<App>().UsePlatformDetect().SetupWithoutStarting();
                AvaloniaSynchronizationContext.InstallIfNeeded();
                var area = Directory.CreateDirectory(Path.GetFullPath(deletionOutput)).FullName;
                CheckZipMemberDeletion(area);
                CheckArchiveMemberFormats(area);
                return 0;
            }
            catch (Exception error) { Console.Error.WriteLine(error); return 1; }
        }
        if (args.Length is 2 or 3 && args[0] == "--zip-names-ui")
        {
            try
            {
                AppBuilder.Configure<App>().UsePlatformDetect().SetupWithoutStarting(); AvaloniaSynchronizationContext.InstallIfNeeded();
                CheckZipNames(Directory.CreateDirectory(Path.GetFullPath(args[1])).FullName, args.Length == 3 ? args[2] : null); return 0;
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        }
        if (args.Length == 2 && args[0] == "--zip-password-ui")
        {
            try
            {
                AppBuilder.Configure<App>().UsePlatformDetect().SetupWithoutStarting(); AvaloniaSynchronizationContext.InstallIfNeeded();
                CheckZipPasswords(Directory.CreateDirectory(Path.GetFullPath(args[1])).FullName); return 0;
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        }
        if (args.Length == 3 && args[0] == "--zip-native-ask")
        {
            try
            {
                AppBuilder.Configure<App>().UsePlatformDetect().SetupWithoutStarting(); AvaloniaSynchronizationContext.InstallIfNeeded();
                CheckNativeExtractionAsk(Directory.CreateDirectory(Path.GetFullPath(args[1])).FullName, args[2]); return 0;
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        }
        if (args.Length == 2 && args[0] == "--zip-extraction-ui")
        {
            try
            {
                AppBuilder.Configure<App>().UsePlatformDetect().SetupWithoutStarting(); AvaloniaSynchronizationContext.InstallIfNeeded();
                var area = Directory.CreateDirectory(Path.GetFullPath(args[1])).FullName;
                CheckZipExtraction(area); return 0;
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        }
        if (args.Length == 2 && args[0] == "--turn-archive-ui")
        {
            try
            {
                AppBuilder.Configure<App>().UsePlatformDetect().SetupWithoutStarting(); AvaloniaSynchronizationContext.InstallIfNeeded();
                CheckArchiveTurnInputs(Path.GetFullPath(args[1])); return 0;
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        }
        if (args.Length == 2 && args[0] == "--resource-profile")
            return MacResourceProfile.Run(args[1]);
        if (args.Length == 1 && args[0] == "--grid-ui")
        {
            try
            {
                AppBuilder.Configure<App>().UsePlatformDetect().SetupWithoutStarting();
                AvaloniaSynchronizationContext.InstallIfNeeded();
                CheckGridCloseout(); return 0;
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        }
        if (args.Length == 2 && args[0] == "--file-operations-native")
        {
            try { CheckNativeFileOperations(Path.GetFullPath(args[1])); if (OperatingSystem.IsWindows()) CheckNativeRenameDialog(Path.GetFullPath(args[1])); return 0; }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        }
        if (args.Length == 2 && args[0] is "--return-position-ui" or "--breadcrumb-ui" or "--management-ui" or "--management-native-dialog" or "--batch-delete-ui" or "--window-ui" or "--spine-ui" or "--turn-ui" or "--turn-modes-ui" or "--turn-loading-ui" or "--saved-mix-ui" or "--zoom-ui" or "--search-ui" or "--menu-icon-ui" or "--transform-ui" or "--playback-ui")
        {
            try
            {
                AppBuilder.Configure<App>().UsePlatformDetect().SetupWithoutStarting(); AvaloniaSynchronizationContext.InstallIfNeeded();
                var area = Path.GetFullPath(args[1]); Directory.CreateDirectory(area);
                if (args[0] == "--return-position-ui") { WritePropertyFixtures(area); CheckReadingReturnPosition(area); return 0; }
                if (args[0] == "--breadcrumb-ui") { CheckBreadcrumbNavigation(area); return 0; }
                if (args[0] == "--window-ui") { CheckWindowPreferences(area); return 0; }
                if (args[0] == "--spine-ui") { CheckSpineTurnRendering(area); return 0; }
                if (args[0] == "--turn-ui") { CheckIntermediateTurnCadence(area); return 0; }
                if (args[0] == "--saved-mix-ui") { CheckSavedDirectoryMix(area); return 0; }
                if (args[0] == "--turn-loading-ui")
                {
                    CheckPageTurnAnimation(area); CheckSpineTurnRendering(area); CheckPacedRapidTurns(area);
                    CheckSingleInputTurn(area); CheckCachedTurn(area); CheckIntermediateTurnCadence(area); return 0;
                }
                if (args[0] == "--turn-modes-ui") { CheckTurnModeMatrix(area, checkSorting: false); return 0; }
                if (args[0] == "--batch-delete-ui") { CheckBatchDeletionUi(area); return 0; }
                if (args[0] == "--zoom-ui") { CheckReadingZoomModes(area); return 0; }
                if (args[0] == "--transform-ui") { CheckReadingRotation(area); return 0; }
                if (args[0] == "--playback-ui") { CheckPlayback(area); return 0; }
                using (var bitmap = new SkiaSharp.SKBitmap(2, 3))
                using (var encoded = bitmap.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100))
                using (var output = File.Create(Path.Combine(area, "dimensions.bmp"))) encoded.SaveTo(output);
                if (args[0] == "--search-ui") { CheckSearch(area); return 0; }
                if (args[0] == "--menu-icon-ui") { CheckMenuGlyphs(); CheckTreePresentation(area); return 0; }
                CheckManagementUi(area, args[0] == "--management-native-dialog"); CheckBatchDeletionUi(area); CheckReadingNavigation(area); CheckArchiveAdjacentNavigation(area); return 0;
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        }
        if (args.Length == 2 && args[0] is "--layout-profile" or "--grid-closeout-profile" or "--cover-benchmark" or "--followup-fixture")
        {
            try
            {
                AppBuilder.Configure<App>().UsePlatformDetect().SetupWithoutStarting();
                AvaloniaSynchronizationContext.InstallIfNeeded();
                if (args[0] == "--layout-profile") ProfileGridPreparation(int.Parse(args[1]));
                else if (args[0] == "--grid-closeout-profile") ProfileGridCloseout(int.Parse(args[1]));
                else if (args[0] == "--followup-fixture") CreateFollowupFixture(Path.GetFullPath(args[1]));
                else ProfileCombinedCover(Path.GetFullPath(args[1]));
                return 0;
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        }
        if (args.Length == 2 && args[0] == "--tree-ui")
        {
            try
            {
                AppBuilder.Configure<App>().UsePlatformDetect().SetupWithoutStarting();
                AvaloniaSynchronizationContext.InstallIfNeeded();
                CheckFolderTreeExpansion(Path.GetFullPath(args[1]));
                return 0;
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        }
        if (args.Length == 2 && args[0] == "--lifecycle")
        {
            LifecycleApp.Mode = args[1];
            var result = AppBuilder.Configure<LifecycleApp>().UsePlatformDetect().StartWithClassicDesktopLifetime(args);
            Console.WriteLine($"Desktop lifetime exited with code {result}");
            return result;
        }
        if (args.Length == 2 && args[0] == "--icon-startup")
        {
            Trace.Listeners.Add(new TextWriterTraceListener(Console.Error));
            Trace.AutoFlush = true;
            StartupIcons.Folder = Path.GetFullPath(args[1]);
            return AppBuilder.Configure<StartupIcons>().UsePlatformDetect().StartWithClassicDesktopLifetime(args);
        }
        if (args is ["--folder-size-ui", var folderSizeOutput])
        {
            try
            {
                AppBuilder.Configure<App>().UsePlatformDetect().SetupWithoutStarting();
                AvaloniaSynchronizationContext.InstallIfNeeded();
                CheckFolderSize(Directory.CreateDirectory(Path.GetFullPath(folderSizeOutput)).FullName);
                return 0;
            }
            catch (Exception error) { Console.Error.WriteLine(error); return 1; }
        }
        if (args is ["--file-properties-ui", var propertiesOutput])
        {
            try
            {
                AppBuilder.Configure<App>().UsePlatformDetect().SetupWithoutStarting();
                AvaloniaSynchronizationContext.InstallIfNeeded();
                var area = Directory.CreateDirectory(Path.GetFullPath(propertiesOutput)).FullName;
                WritePropertyFixtures(area);
                CheckFileProperties(area);
                CheckSpreadProperties(area, PageTurnStyle.Direct);
                CheckSpreadProperties(area, PageTurnStyle.Paper);
                return 0;
            }
            catch (Exception error) { Console.Error.WriteLine(error); return 1; }
        }
        if (args is ["--exif-focus-native", var exifFocusOutput])
        {
            ExifFocusProbeApp.Fixture = Directory.CreateDirectory(Path.GetFullPath(exifFocusOutput)).FullName;
            return AppBuilder.Configure<ExifFocusProbeApp>().UsePlatformDetect().StartWithClassicDesktopLifetime(args);
        }
        if (args.Length == 2 && args[0] == "--properties")
        {
            var path = Path.GetFullPath(args[1]);
            var reader = new FilePropertyReader();
            var result = reader.ReadAsync(new(ContentLocation.Local(path), Path.GetFileName(path), false, null), CancellationToken.None).GetAwaiter().GetResult();
            Console.WriteLine("DPI: " + result.Values.GetValueOrDefault(PropertyField.Resolution));
            if (OperatingSystem.IsWindows()) Console.WriteLine("Windows: " + WindowsImageProperties.ReadResolution(path, CancellationToken.None)?.Display);
            foreach (var directory in MetadataExtractor.ImageMetadataReader.ReadMetadata(path))
                foreach (var tag in directory.Tags.Where(tag => tag.Name.Contains("Resolution") || tag.Name.Contains("Density") || tag.Name.Contains("Units")))
                    Console.WriteLine(directory.Name + " / " + tag.Name + ": " + tag.Description);
            return 0;
        }
        if (args.Length == 2 && args[0] is "--reading-memory" or "--fitted-memory" or "--fitted-4k-memory" or "--fitted-4k-static-memory" or "--repeat-reading-memory")
        {
            try
            {
                AppBuilder.Configure<App>().UsePlatformDetect().SetupWithoutStarting();
                CheckReadingMemory(Path.GetFullPath(args[1]), args[0] != "--reading-memory",
                    args[0].Contains("4k") || args[0] == "--repeat-reading-memory", !args[0].Contains("static"), args[0] == "--repeat-reading-memory" ? 10 : 0);
                return 0;
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        }
        if (args.Length == 2 && args[0] == "--cover-profile")
        {
            AppBuilder.Configure<App>().UsePlatformDetect().SetupWithoutStarting();
            var path = Path.GetFullPath(args[1]);
            var sources = new ContentSources(new LocalContentSource(), new ZipContentSource());
            var list = sources.Resolve(ContentLocation.Local(path)).ListAsync(ContentLocation.Local(path), CancellationToken.None);
            Pump(list);
            foreach (var item in list.Result.Where(item => item.IsDirectory || FileFormats.IsZip(item.Name)))
            {
                var location = item.IsDirectory ? item.Location : ZipContentSource.Root(item.Location.FilePath);
                var timer = Stopwatch.StartNew();
                var find = ((IFolderCoverSource)sources.Resolve(location)).FindCoverAsync(location, CancellationToken.None); Pump(find);
                var findMs = timer.Elapsed.TotalMilliseconds;
                timer.Restart();
                var thumbnail = new ThumbnailService(sources).ReadAsync(item, CancellationToken.None); Pump(thumbnail);
                using var image = thumbnail.Result;
                Console.WriteLine($"COVER {item.Name}: discovery={findMs:F1}ms; discovery+read+decode={timer.Elapsed.TotalMilliseconds:F1}ms; found={find.Result?.Name}; pixels={image?.PixelSize}");
            }
            return 0;
        }
        if (args.Length == 2 && args[0] == "--pipeline-fixture")
        {
            CreatePipelineFixture(Path.GetFullPath(args[1]));
            return 0;
        }
        try { Run(skipReadingRegressions: args.Length == 1 && args[0] == "--baseline-ui"); return 0; }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }

    private static void ProfileGridPreparation(int count)
    {
        var grid = new FileGrid(); using var owner = new TestWindow(grid); Layout(owner.Window);
        var entries = Enumerable.Range(0, count).Select(i => new FileEntry(new ContentItem(
            ContentLocation.Local(Path.Combine(Path.GetTempPath(), $"layout-{i}.jpg")),
            $"{i:00000}-文件名完整显示-" + new string('测', 64) + ".jpg", false, null))).ToArray();
        var watch = Stopwatch.StartNew();
        var last = 0d; var maxGap = 0d; var pulses = 0;
        var timer = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(10) };
        timer.Tick += (_, _) => { var now = watch.Elapsed.TotalMilliseconds; maxGap = Math.Max(maxGap, now - last); last = now; pulses++; };
        timer.Start();
        var allocated = GC.GetTotalAllocatedBytes(true);
        var prepare = typeof(FileGrid).GetMethod("PrepareNamesAsync");
        object? prepared = null;
        if (prepare is not null)
        {
            var task = (Task)prepare.Invoke(grid, new object[] { entries, CancellationToken.None })!;
            Pump(task, 60000); prepared = task.GetType().GetProperty("Result")!.GetValue(task);
        }
        var publish = Stopwatch.StartNew();
        var setter = typeof(FileGrid).GetMethod("SetEntries")!;
        setter.Invoke(grid, setter.GetParameters().Length == 1 ? new object?[] { entries } : new object?[] { entries, prepared });
        var publishMs = publish.Elapsed.TotalMilliseconds;
        Layout(owner.Window);
        var completeMs = watch.Elapsed.TotalMilliseconds;
        Pump(Task.Delay(30)); timer.Stop();
        Console.WriteLine($"LAYOUT count={count}; prepare+publish+layout={completeMs:F1}ms; publish={publishMs:F1}ms; max-input-pulse-gap={maxGap:F1}ms; pulses={pulses}; allocated={(GC.GetTotalAllocatedBytes(true) - allocated) / 1048576d:F1}MiB; realized={grid.FindControl<ListBox>("RowsList")!.GetRealizedContainers().Count()}");
        setter.Invoke(grid, setter.GetParameters().Length == 1 ? new object?[] { Array.Empty<FileEntry>() }
            : new object?[] { Array.Empty<FileEntry>(), null });
        foreach (var entry in entries) entry.Dispose();
    }

    // Reflection for the completion hook/group overload lets this exact probe run against the saved baseline.
    private static void AwaitGrid(FileGrid grid)
    {
        Task pending;
        do
        {
            pending = typeof(FileGrid).GetProperty("LayoutCompletion")?.GetValue(grid) as Task ?? Task.CompletedTask;
            Pump(pending, 60000);
        }
        while (typeof(FileGrid).GetProperty("LayoutCompletion")?.GetValue(grid) is Task latest && !ReferenceEquals(pending, latest));
    }

    private static void ProfileGridCloseout(int count)
    {
        var grid = new FileGrid(); using var owner = new TestWindow(grid); Layout(owner.Window);
        var entries = Enumerable.Range(0, count).Select(i => new FileEntry(new ContentItem(
            ContentLocation.Local(Path.Combine(Path.GetTempPath(), $"closeout-{i}.jpg")),
            $"{i:00000}-完整中文名称-" + new string('测', 64) + (i % 2 == 0 ? ".jpg" : ".png"), false, i))).ToArray();
        var prepare = grid.PrepareNamesAsync(entries, CancellationToken.None); Pump(prepare, 60000);
        grid.SetEntries(entries, prepare.Result); Layout(owner.Window);
        var group = typeof(FileGrid).GetMethod("SetGrouping")!;
        void Group(ContentGroupField field) => group.Invoke(grid, group.GetParameters().Length == 2
            ? new object[] { field, false } : new object[] { field, false, true });
        var watch = Stopwatch.StartNew(); var last = 0d; var gap = 0d; var pulses = 0;
        var timer = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(10) };
        timer.Tick += (_, _) => { var now = watch.Elapsed.TotalMilliseconds; gap = Math.Max(gap, now - last); last = now; pulses++; };
        timer.Start();
        var allocated = GC.GetTotalAllocatedBytes(true);
        for (var round = 0; round < 10; round++)
        {
            foreach (var size in new[] { ThumbnailSize.Small, ThumbnailSize.Large, ThumbnailSize.Medium })
            { grid.SetThumbnailSize(size); Layout(owner.Window); }
            Group(ContentGroupField.Type); Layout(owner.Window);
            Group(ContentGroupField.None); Layout(owner.Window);
            Layout(owner.Window, 600); Layout(owner.Window);
            using var process = Process.GetCurrentProcess(); process.Refresh();
            Console.WriteLine($"ROUND {round + 1}: private={process.PrivateMemorySize64 / 1048576d:F1}MiB; working-set={process.WorkingSet64 / 1048576d:F1}MiB; managed={GC.GetTotalMemory(false) / 1048576d:F1}MiB; rows={grid.FindControl<ListBox>("RowsList")!.Items.Count}");
        }
        Pump(Task.Delay(30)); timer.Stop();
        Console.WriteLine($"GRID count={count}; rounds=10; total={watch.Elapsed.TotalMilliseconds:F1}ms; max-input-pulse-gap={gap:F1}ms; pulses={pulses}; allocated={(GC.GetTotalAllocatedBytes(true) - allocated) / 1048576d:F1}MiB");
        var beforeKeys = GC.GetTotalAllocatedBytes(true); watch.Restart();
        grid.Select(entries[count / 2]);
        for (var i = 0; i < 500; i++) grid.RaiseEvent(new KeyEventArgs
            { RoutedEvent = InputElement.KeyDownEvent, Key = i % 2 == 0 ? Key.Down : Key.Up });
        Console.WriteLine($"KEYS count=500; total={watch.Elapsed.TotalMilliseconds:F1}ms; allocated={(GC.GetTotalAllocatedBytes(true) - beforeKeys) / 1048576d:F1}MiB");
        grid.Select(null); Layout(owner.Window);
        var scroll = grid.FindControl<ListBox>("RowsList")!.GetVisualDescendants().OfType<ScrollViewer>().First();
        scroll.Offset = default; Layout(owner.Window);
        void Set(string name, object value) => typeof(FileGrid).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(grid, value);
        Set("dragScroll", scroll); Set("dragStart", (Point?)new Point(80, 100)); Set("contentOrigin", default(Point));
        var drag = typeof(FileGrid).GetMethod("UpdateDrag", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var beforeDrag = GC.GetTotalAllocatedBytes(true); watch.Restart();
        for (var i = 0; i < 500; i++) { Set("dragPoint", new Point(500, 350 + i % 20)); drag.Invoke(grid, new object[] { false }); }
        Console.WriteLine($"DRAG count=500; total={watch.Elapsed.TotalMilliseconds:F1}ms; allocated={(GC.GetTotalAllocatedBytes(true) - beforeDrag) / 1048576d:F1}MiB; selected={grid.SelectedEntries.Count}");
        typeof(FileGrid).GetMethod("EndDrag", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(grid, null);
        grid.SetEntries(Array.Empty<FileEntry>()); Layout(owner.Window); Pump(Task.Delay(1000));
        using var final = Process.GetCurrentProcess(); final.Refresh();
        Console.WriteLine($"CLEARED private={final.PrivateMemorySize64 / 1048576d:F1}MiB; managed={GC.GetTotalMemory(false) / 1048576d:F1}MiB; rows={grid.FindControl<ListBox>("RowsList")!.Items.Count}; realized={grid.FindControl<ListBox>("RowsList")!.GetRealizedContainers().Count()}");
        foreach (var entry in entries) entry.Dispose();
    }

    private static void CreateFollowupFixture(string area)
    {
        Directory.CreateDirectory(area);
        var path = Path.Combine(area, "many-entries.zip");
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        using (var pixels = new SkiaSharp.SKBitmap(128, 192))
        {
            pixels.Erase(SkiaSharp.SKColors.CornflowerBlue);
            using var encoded = pixels.Encode(SkiaSharp.SKEncodedImageFormat.Jpeg, 90);
            using var output = archive.CreateEntry("01.jpg").Open(); encoded.SaveTo(output);
        }
        for (var i = 0; i < 12000; i++) archive.CreateEntry($"chapter-{i / 100:000}/notes-{i:00000}.txt");
        Console.WriteLine("Created synthetic ZIP with one cover and twelve thousand non-image entries.");
    }

    private static void ProfileCombinedCover(string area)
    {
        var item = new ContentItem(ContentLocation.Local(Path.Combine(area, "many-entries.zip")), "many-entries.zip", false, null);
        var service = new ThumbnailService(new ContentSources(new LocalContentSource(), new ZipContentSource()));
        void Read()
        {
            var task = service.ReadAsync(item, CancellationToken.None); Pump(task, 30000);
            using var image = task.Result;
            if (image?.PixelSize != new PixelSize(128, 192)) throw new Exception("Cover benchmark returned an incorrect image");
        }
        Read(); // Warm the decoder and system cache in both processes before the measured repetitions.
        var allocated = GC.GetTotalAllocatedBytes(true); var watch = Stopwatch.StartNew();
        for (var i = 0; i < 12; i++) Read();
        watch.Stop(); using var process = Process.GetCurrentProcess(); process.Refresh();
        Console.WriteLine($"COVER repetitions=12; total={watch.Elapsed.TotalMilliseconds:F1}ms; average={watch.Elapsed.TotalMilliseconds / 12:F1}ms; allocated={(GC.GetTotalAllocatedBytes(true) - allocated) / 1048576d:F1}MiB; private={process.PrivateMemorySize64 / 1048576d:F1}MiB; peak-working-set={process.PeakWorkingSet64 / 1048576d:F1}MiB");
    }

    private sealed class LifecycleApp : App
    {
        public static string Mode = "close";
        protected override MainWindow CreateMainWindow()
        {
            var area = Path.Combine(Path.GetTempPath(), "LazyCat-lifecycle-" + Guid.NewGuid());
            return new MainWindow(new RecentFilesStore(Path.Combine(area, "recent.json")),
                sortSettings: new SortSettingsStore(Path.Combine(area, "sort.json")),
                thumbnailSettings: new ThumbnailSettingsStore(Path.Combine(area, "thumbs.json")),
                themeSettings: new ThemeSettingsStore(Path.Combine(area, "appearance.json")),
                playbackSettings: new PlaybackSettingsStore(Path.Combine(area, "playback.json")),
                windowSettings: new WindowSettingsStore(Path.Combine(area, "window.json")))
                { ShowInTaskbar = false, Opacity = 0 };
        }
        public override void Initialize()
        {
            Name = "LazyCat";
            RequestedThemeVariant = Mode.EndsWith("-dark", StringComparison.Ordinal)
                ? Avalonia.Styling.ThemeVariant.Dark : Avalonia.Styling.ThemeVariant.Light;
            Styles.Add(new Avalonia.Themes.Fluent.FluentTheme());
        }
        public override void OnFrameworkInitializationCompleted()
        {
            // Use the production App's window, menu installation and close cleanup.
            base.OnFrameworkInitializationCompleted();
            var desktop = (Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime)ApplicationLifetime!;
            var window = (MainWindow)desktop.MainWindow!;
            window.Opened += async (_, _) =>
            {
                try
                {
                    // Let the production location monitor complete a tick before exiting.
                    await Task.Delay(2300);
                    var sort = window.FindControl<MenuItem>("SortMenu")!;
                    for (var i = 0; i < 4; i++)
                    {
                        sort.Items.OfType<MenuItem>().Single(item => item.Header as string == (i % 2 == 0 ? "大小" : "名称"))
                            .RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                        await Task.Delay(20);
                    }
                    window.Closed += (_, _) => Console.WriteLine("Production window closed");
                    var action = Mode.Split('-')[0];
                    Console.WriteLine("Application menu: " + string.Join(", ", NativeMenu.GetMenu(this)!.Items.OfType<NativeMenuItem>().Select(item => item.Header)));
                    if (action == "quit")
                    {
                        var quit = NativeMenu.GetMenu(this)!.Items.OfType<NativeMenuItem>()
                            .Single(item => item.Gesture?.Key == Key.Q && item.Gesture.KeyModifiers == KeyModifiers.Meta);
                        var bridge = typeof(NativeMenuItem).GetInterfaces().Single(type => type.Name == "INativeMenuItemExporterEventsImplBridge");
                        bridge.GetMethod("RaiseClicked")!.Invoke(quit, null);
                    }
                    else if (action == "close") window.Close();
                    else throw new ArgumentException("Unknown lifecycle mode: " + Mode);
                }
                catch (Exception ex) { Console.Error.WriteLine(ex); desktop.Shutdown(1); }
            };
        }
    }

    private static void CheckNativeFileOperations(string area)
    {
        Directory.CreateDirectory(area);
        var folder = Path.Combine(area, "native-trash-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, "recycle-check.txt"); File.WriteAllText(path, "LazyCat disposable native recycle test");
        var operations = new FileOperations();
        operations.RecycleAsync(ContentLocation.Local(path), CancellationToken.None).GetAwaiter().GetResult();
        Check(!File.Exists(path), "Native recycle moves the disposable file out of its original location");
        File.WriteAllText(path, "LazyCat disposable native recycle test");
        var child = Path.Combine(folder, "测试目录"); Directory.CreateDirectory(child); File.WriteAllText(Path.Combine(child, "child.txt"), "child");
        operations.RecycleAsync(ContentLocation.Local(child), CancellationToken.None).GetAwaiter().GetResult();
        Check(!Directory.Exists(child), "Native recycle removes the disposable directory from its original location");
        Directory.CreateDirectory(child); File.WriteAllText(Path.Combine(child, "child.txt"), "child");
        Console.WriteLine("Native fixture preserved at " + folder);
        var caseTarget = Path.Combine(folder, "CaseFolder"); Directory.CreateDirectory(caseTarget);
        operations.RenameAsync(ContentLocation.Local(caseTarget), "casefolder", CancellationToken.None).GetAwaiter().GetResult();
        Check(Directory.GetDirectories(folder).Any(value => Path.GetFileName(value) == "casefolder"), "Native filesystem rename supports a case-only directory name change");
        if (OperatingSystem.IsMacOS())
        {
            var caseFile = Path.Combine(folder, "CaseFile.txt");
            File.WriteAllText(caseFile, "case-only file");
            operations.RenameAsync(ContentLocation.Local(caseFile), "casefile.txt", CancellationToken.None).GetAwaiter().GetResult();
            Check(Directory.GetFiles(folder).Any(value => Path.GetFileName(value) == "casefile.txt")
                && File.ReadAllText(Path.Combine(folder, "casefile.txt")) == "case-only file",
                "Mac case-only file rename updates the actual spelling without changing content");
            var collision = Path.Combine(folder, "existing.txt"); File.WriteAllText(collision, "existing content");
            try
            {
                operations.RenameAsync(ContentLocation.Local(path), "existing.txt", CancellationToken.None).GetAwaiter().GetResult();
                throw new Exception("Mac collision rename unexpectedly succeeded");
            }
            catch (IOException) { }
            Check(File.ReadAllText(path) == "LazyCat disposable native recycle test" && File.ReadAllText(collision) == "existing content",
                "Mac rename rejects a distinct existing file and preserves both contents");
            try
            {
                operations.RenameAsync(ContentLocation.Local(child), "casefolder", CancellationToken.None).GetAwaiter().GetResult();
                throw new Exception("Mac directory collision rename unexpectedly succeeded");
            }
            catch (IOException) { }
            Check(File.ReadAllText(Path.Combine(child, "child.txt")) == "child"
                && Directory.Exists(Path.Combine(folder, "casefolder")),
                "Mac directory collision rename preserves both directories");
        }
        if (OperatingSystem.IsWindows())
        {
            File.WriteAllText(Path.Combine(folder, "existing.txt"), "existing");
            var renamed = operations.RenameAsync(ContentLocation.Local(path), "existing.txt", CancellationToken.None).GetAwaiter().GetResult();
            Check(renamed.After != Path.Combine(folder, "existing.txt") && File.ReadAllText(renamed.After!) == "LazyCat disposable native recycle test"
                && File.ReadAllText(Path.Combine(folder, "existing.txt")) == "existing", "Windows Shell generates the collision name and reports the real file path");
            var destination = Path.Combine(folder, "existing-folder"); Directory.CreateDirectory(destination);
            File.WriteAllText(Path.Combine(destination, "existing.txt"), "existing folder");
            var renamedFolder = operations.RenameAsync(ContentLocation.Local(child), "existing-folder", CancellationToken.None).GetAwaiter().GetResult();
            Check(renamedFolder.After != destination && File.ReadAllText(Path.Combine(renamedFolder.After!, "child.txt")) == "child"
                && File.ReadAllText(Path.Combine(destination, "existing.txt")) == "existing folder", "Native folder collision rename preserves both directories without merging");
        }
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static void CheckNativeRenameDialog(string area)
    {
        var folder = Directory.CreateDirectory(Path.Combine(area, "native-dialog-" + Guid.NewGuid().ToString("N"))).FullName;
        var path = Path.Combine(folder, "locked.txt"); File.WriteAllText(path, "native dialog check");
        var operations = new FileOperations();
        using var locked = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        var rename = operations.RenameAsync(ContentLocation.Local(path), "renamed.txt", CancellationToken.None);
        var timer = Stopwatch.StartNew();
        var dialog = IntPtr.Zero;
        while (dialog == IntPtr.Zero && !rename.IsCompleted && timer.Elapsed < TimeSpan.FromSeconds(15))
        {
            NativeDialogCheck.EnumWindows((window, _) =>
            {
                NativeDialogCheck.GetWindowThreadProcessId(window, out var process);
                if (process == Environment.ProcessId && NativeDialogCheck.IsWindowVisible(window))
                {
                    var title = new System.Text.StringBuilder(256);
                    NativeDialogCheck.GetWindowText(window, title, title.Capacity);
                    if (!title.ToString().Contains("正在使用") && !title.ToString().Contains("in use", StringComparison.OrdinalIgnoreCase)) return true;
                    Console.WriteLine($"Native rename error visible after {timer.Elapsed.TotalMilliseconds:F1} ms: {title}");
                    dialog = window;
                    return false;
                }
                return true;
            }, IntPtr.Zero);
            if (dialog == IntPtr.Zero) Thread.Sleep(30);
        }
        // Close only a native window belonging to this disposable test process.
        if (dialog != IntPtr.Zero) NativeDialogCheck.PostMessage(dialog, 0x0010, IntPtr.Zero, IntPtr.Zero);
        Check(dialog != IntPtr.Zero, "A locked rename displays the actual Windows Shell dialog");
        Check(SpinWait.SpinUntil(() => rename.IsCompleted, TimeSpan.FromSeconds(10)), "Cancelling the native error dialog completes the rename request");
        try { rename.GetAwaiter().GetResult(); throw new Exception("Locked rename unexpectedly succeeded"); }
        catch (IOException) { }
        catch (System.Runtime.InteropServices.COMException) { }
        Check(File.Exists(path) && !File.Exists(Path.Combine(folder, "renamed.txt")),
            "Cancelling the native dialog preserves the source and does not record a successful rename");
    }
    private static class NativeDialogCheck
    {
        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        private struct Message
        {
            public IntPtr Window;
            public uint Id;
            public UIntPtr WParam;
            public IntPtr LParam;
            public uint Time;
            public int X, Y;
            public uint Private;
        }
        public static void PumpMessages()
        {
            while (PeekMessage(out var message, IntPtr.Zero, 0, 0, 1))
            { TranslateMessage(ref message); DispatchMessage(ref message); }
        }
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
        private static extern bool PeekMessage(out Message message, IntPtr window, uint min, uint max, uint remove);
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
        private static extern bool TranslateMessage(ref Message message);
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern IntPtr DispatchMessage(ref Message message);
        public delegate bool WindowCallback(IntPtr window, IntPtr parameter);
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
        public static extern bool EnumWindows(WindowCallback callback, IntPtr parameter);
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        public static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
        public static extern bool IsWindowVisible(IntPtr window);
        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        public static extern int GetWindowText(IntPtr window, System.Text.StringBuilder text, int capacity);
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
        public static extern bool PostMessage(IntPtr window, uint message, IntPtr wparam, IntPtr lparam);
    }
    private sealed class TestTrash(string root) : ITrashService
    {
        public Task RecycleAsync(string path, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Directory.CreateDirectory(root); var destination = Path.Combine(root, Guid.NewGuid().ToString("N"));
            if (Directory.Exists(path)) Directory.Move(path, destination); else File.Move(path, destination);
            return Task.CompletedTask;
        }
    }
    private sealed class TestNameSearch : IContentSearchService
    {
        public Task<SearchResult> SearchAsync(ContentLocation root, string text, CancellationToken token, IProgress<int>? progress = null)
        {
            token.ThrowIfCancellationRequested();
            var items = Directory.GetFiles(root.FilePath).Where(path => Path.GetFileName(path).Contains(text, StringComparison.OrdinalIgnoreCase))
                .Select(path => new ContentItem(ContentLocation.Local(path), Path.GetFileName(path), false, new FileInfo(path).Length)).ToArray();
            return Task.FromResult(new SearchResult(items, 0, false, false));
        }
    }
    private static void CheckFileOperations()
    {
        var root = Path.Combine(Path.GetTempPath(), "LazyCat-management-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
        var path = Path.Combine(root, "old.bmp"); var renamed = Path.Combine(root, "new.bmp");
        // Existing bitmap fixture bytes are unnecessary for service-only checks.
        File.WriteAllText(path, "original");
        var operations = new FileOperations(new TestTrash(Path.Combine(root, "trash")));
        var rename = operations.RenameAsync(ContentLocation.Local(path), "new.bmp", CancellationToken.None); Pump(rename);
        Check(!File.Exists(path) && File.ReadAllText(renamed) == "original", "Single-item rename preserves content at the new path");
        var invalid = operations.RenameAsync(ContentLocation.Local(renamed), "../escape.bmp", CancellationToken.None);
        try { Pump(invalid); throw new Exception("Invalid rename succeeded"); } catch (ArgumentException) { }
        Check(File.Exists(renamed), "Rename rejects path traversal and leaves the source intact");
        Pump(operations.RecycleAsync(ContentLocation.Local(renamed), CancellationToken.None));
        Check(!File.Exists(renamed) && Directory.GetFiles(Path.Combine(root, "trash")).Select(File.ReadAllText).Single() == "original",
            "Recycle delegates to the trash service and preserves the file contents");
        File.WriteAllText(renamed, "original");
        using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
        try { Pump(operations.RecycleAsync(ContentLocation.Local(renamed), cancelled.Token)); throw new Exception("Cancelled recycle ran"); } catch (OperationCanceledException) { }
        Check(File.Exists(renamed), "Pre-cancelled file operations do not change filesystem contents");
        try { FileOperations.RequireTarget(new ContentLocation(Path.Combine(root, "book.zip"), "image.jpg")); throw new Exception("Member writable"); } catch (NotSupportedException) { }
        Check(true, "Archive members stay read-only for file management");
        var store = new RecentFilesStore(Path.Combine(root, "recent.json")); store.Record(renamed);
        store.ApplyPathChange(root, root + "-renamed", true);
        Check(store.Files.Single() == Path.Combine(root + "-renamed", "new.bmp"), "Directory renames rewrite recent descendant paths on component boundaries");
        Check(FilePathChanges.Rewrite(root + "-other/a.jpg", root, "elsewhere", true) == root + "-other/a.jpg", "Path rewrites do not affect same-prefix sibling names");
    }

    private sealed class FailingTrash(Exception error) : ITrashService
    {
        public Task RecycleAsync(string path, CancellationToken token) => Task.FromException(error);
    }

    private sealed class BatchTrash(string root) : ITrashService
    {
        public readonly List<string> Attempts = [];
        public readonly TaskCompletionSource Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task Release = Task.CompletedTask;
        public string? FailPath;
        public async Task RecycleAsync(string path, CancellationToken token)
        {
            Attempts.Add(path); Entered.TrySetResult();
            await Release.WaitAsync(token);
            if (path == FailPath) throw new UnauthorizedAccessException("Batch permission fixture");
            await new TestTrash(root).RecycleAsync(path, token);
        }
    }

    private static void CheckBatchDeletionUi(string fixture)
    {
        var area = Directory.CreateDirectory(Path.Combine(fixture, "batch-deletion-ui")).FullName;
        var trash = new BatchTrash(Path.Combine(fixture, "batch-trash"));
        var store = new RecentFilesStore(Path.Combine(fixture, "batch-recent.json"));
        var window = new MainWindow(store, searches: new TestNameSearch(), fileOperations: new FileOperations(trash))
            { ShowInTaskbar = false, Opacity = 0, Position = new PixelPoint(-20000, -20000) };
        window.Show(); Layout(window);
        var type = typeof(MainWindow); var flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var delete = type.GetMethod("DeleteTargetAsync", flags)!;
        var grid = window.FindControl<FileGrid>("FileList")!;
        string FileFixture(string name) { var path = Path.Combine(area, name); File.WriteAllText(path, name); return path; }
        void Refresh() { Pump((Task)type.GetMethod("RefreshCurrentDirectory", flags)!.Invoke(window, null)!, 15000); Layout(window); }
        int Request() => (int)type.GetField("directoryRequest", flags)!.GetValue(window)!;
        void Select(params string[] paths) => grid.RestoreView(paths.Select(ContentLocation.Local), grid.ScrollOffset);
        Task Delete() => (Task)delete.Invoke(window, new object[] { grid.SelectedEntry! })!;
        try
        {
            var first = FileFixture("first.txt"); var second = FileFixture("second.txt"); var keep = FileFixture("keep.txt");
            store.Record(first); store.Record(second); store.Record(keep);
            Pump((Task)type.GetMethod("OpenDirectory", flags, [typeof(string), typeof(string)])!.Invoke(window, new object?[] { area, null })!, 15000);
            Select(first, second);
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            trash.Release = release.Task;
            type.GetMethod("ShowFileContextMenu", flags)!.Invoke(window, new object[] { grid, grid.SelectedEntry! });
            var item = grid.ContextMenu!.Items.OfType<MenuItem>().Single(menu => menu.Header as string is "移动到废纸篓" or "移动到回收站");
            Check(item.IsEnabled && grid.SelectedEntries.Count == 2, "Right-click deletion keeps the complete multi-selection enabled");
            var before = Request();
            item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            WaitUntil(() => trash.Entered.Task.IsCompleted);
            try
            {
                var duplicate = Delete();
                Check(duplicate.IsCompleted && trash.Attempts.Count == 1 && Request() == before,
                    "Batch deletion holds the operation guard without intermediate list refreshes");
                Select(keep);
            }
            finally { release.TrySetResult(); }
            WaitUntil(() => !(bool)type.GetField("fileOperationBusy", flags)!.GetValue(window)!, 15000);
            Check(!File.Exists(first) && !File.Exists(second) && File.Exists(keep) && trash.Attempts.Count == 2,
                "The actual context-menu command deletes the original selected files even if selection changes while waiting");
            Check(Request() == before + 1 && !store.Files.Contains(first) && !store.Files.Contains(second) && store.Files.Contains(keep),
                "A batch refreshes once and removes every successful deletion from recent records");

            var folder1 = Directory.CreateDirectory(Path.Combine(area, "folder-one")).FullName;
            var folder2 = Directory.CreateDirectory(Path.Combine(area, "folder-two")).FullName;
            File.WriteAllText(Path.Combine(folder1, "child.txt"), "child");
            File.WriteAllText(Path.Combine(folder2, "child.txt"), "child");
            var mixed = FileFixture("mixed.txt");
            Refresh(); Select(folder1, folder2, mixed); Pump(Delete(), 15000);
            Check(!Directory.Exists(folder1) && !Directory.Exists(folder2) && !File.Exists(mixed) && File.Exists(keep),
                "Batch deletion supports multiple folders and mixed files while preserving unselected entries");

            var good1 = FileFixture("good-one.txt"); var denied = FileFixture("denied.txt"); var good2 = FileFixture("good-two.txt");
            trash.FailPath = denied;
            Refresh(); Select(good1, denied, good2); before = Request();
            var partial = Delete();
            WaitUntil(() => window.OwnedWindows.Any() || partial.IsCompleted, 15000);
            Check(window.OwnedWindows.Count() == 1 && File.Exists(denied) && !File.Exists(good1) && !File.Exists(good2),
                "A failed batch member does not prevent other selected files from reaching trash");
            var notice = window.OwnedWindows.Single();
            Check(notice.Title == "无法删除" && notice.GetLogicalDescendants().OfType<TextBlock>().Single(text => text.Name == "DeleteErrorText")
                .Text!.Contains(denied) && grid.SelectedEntries.Count == 1 && grid.SelectedEntry!.Location.FilePath == denied && Request() == before + 1,
                "Partial deletion shows one failure report and retains the failed entry selected after one refresh");
            notice.Close(); Pump(partial, 15000);
            trash.FailPath = null;

            var allFailed1 = FileFixture("all-failed-one.txt"); var allFailed2 = FileFixture("all-failed-two.txt");
            Refresh(); Select(allFailed1, allFailed2); before = Request();
            var entriesBefore = type.GetField("currentEntries", flags)!.GetValue(window);
            type.GetField("fileOperations", flags)!.SetValue(window, new FileOperations(new FailingTrash(new IOException("Batch disk unavailable"))));
            var allFailed = Delete();
            WaitUntil(() => window.OwnedWindows.Any() || allFailed.IsCompleted, 15000);
            notice = window.OwnedWindows.Single();
            var message = notice.GetLogicalDescendants().OfType<TextBlock>().Single(text => text.Name == "DeleteErrorText").Text!;
            Check(message.Contains(allFailed1) && message.Contains(allFailed2) && File.Exists(allFailed1) && File.Exists(allFailed2),
                "An entirely failed batch reports both paths and leaves both files intact");
            Check(Request() == before && ReferenceEquals(entriesBefore, type.GetField("currentEntries", flags)!.GetValue(window))
                && grid.SelectedEntries.Count == 2 && notice.GetLogicalDescendants().OfType<ScrollViewer>().Any(scroll => scroll.MaxHeight == 360),
                "A fully failed batch retains the original list and selection with scrollable error details");
            notice.Close(); Pump(allFailed, 15000);
            type.GetField("fileOperations", flags)!.SetValue(window, new FileOperations(trash));

            var keyboard1 = FileFixture("keyboard-one.txt"); var keyboard2 = FileFixture("keyboard-two.txt");
            Refresh(); Select(keyboard1, keyboard2);
            var key = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Delete };
            Check((bool)type.GetMethod("HandleFileOperationKey", flags)!.Invoke(window, new object[] { key })! && key.Handled,
                "Delete shortcut accepts a multi-selection through the same guarded operation");
            WaitUntil(() => !(bool)type.GetField("fileOperationBusy", flags)!.GetValue(window)!, 15000);
            Check(!File.Exists(keyboard1) && !File.Exists(keyboard2) && File.Exists(keep), "Delete shortcut recycles all selected files only");

            var parent = Directory.CreateDirectory(Path.Combine(area, "overlap")).FullName;
            var child = Path.Combine(parent, "child.txt"); File.WriteAllText(child, "child");
            var overlapping = new[] { new FileEntry(new ContentItem(ContentLocation.Local(parent), "overlap", true, null)),
                new FileEntry(new ContentItem(ContentLocation.Local(child), "child.txt", false, null)) };
            grid.SetEntries(overlapping); grid.SelectAll(); var attempts = trash.Attempts.Count;
            Pump(Delete(), 15000);
            Check(!Directory.Exists(parent) && trash.Attempts.Count == attempts + 1 && !window.OwnedWindows.Any(),
                "Overlapping parent and child selections recycle the parent only without a missing-child error");
            foreach (var entry in overlapping) entry.Dispose();

            var protectedEntries = new[] { new FileEntry(new ContentItem(ContentLocation.Local(keep), "keep.txt", false, null)),
                new FileEntry(new ContentItem(new ContentLocation(Path.Combine(area, "virtual.zip"), "member.txt"), "member.txt", false, null)) };
            grid.SetEntries(protectedEntries); grid.SelectAll(); attempts = trash.Attempts.Count;
            Pump(Delete());
            Check(File.Exists(keep) && trash.Attempts.Count == attempts, "A selection containing a read-only archive member cannot delete local files accidentally");
            foreach (var entry in protectedEntries) entry.Dispose();

            var rootEntries = new[] { new FileEntry(new ContentItem(ContentLocation.Local(keep), "keep.txt", false, null)),
                new FileEntry(new ContentItem(ContentLocation.Local(Path.GetPathRoot(area)!), "root", true, null)) };
            grid.SetEntries(rootEntries); grid.SelectAll(); attempts = trash.Attempts.Count;
            Pump(Delete());
            Check(File.Exists(keep) && trash.Attempts.Count == attempts, "A selection containing a filesystem root is rejected before any file operation");
            foreach (var entry in rootEntries) entry.Dispose();

            if (OperatingSystem.IsMacOS() || OperatingSystem.IsWindows())
            {
                type.GetField("fileOperations", flags)!.SetValue(window, new FileOperations());
                var nativeFile = FileFixture("native-batch.txt");
                var nativeFolder = Directory.CreateDirectory(Path.Combine(area, "native-batch-folder")).FullName;
                File.WriteAllText(Path.Combine(nativeFolder, "child.txt"), "native batch fixture");
                Refresh(); Select(nativeFile, nativeFolder); Pump(Delete(), 15000);
                Check(!File.Exists(nativeFile) && !Directory.Exists(nativeFolder) && File.Exists(keep) && !window.OwnedWindows.Any(),
                    "Native trash accepts a selected file and nonempty folder through the batch UI operation");
                if (OperatingSystem.IsWindows())
                {
                    var completed = FileFixture("native-cancel-1.txt");
                    var locked = FileFixture("native-cancel-2.txt");
                    var remaining = FileFixture("native-cancel-3.txt");
                    store.Record(completed); store.Record(locked); store.Record(remaining);
                    Refresh(); Select(completed, locked, remaining); before = Request();
                    using var held = new FileStream(locked, FileMode.Open, FileAccess.Read, FileShare.Read);
                    var batch = Delete();
                    var nativeWindow = IntPtr.Zero;
                    try
                    {
                        WaitUntil(() =>
                        {
                            NativeDialogCheck.PumpMessages();
                            NativeDialogCheck.EnumWindows((candidate, _) =>
                            {
                                NativeDialogCheck.GetWindowThreadProcessId(candidate, out var process);
                                if (process != Environment.ProcessId || !NativeDialogCheck.IsWindowVisible(candidate)) return true;
                                var title = new System.Text.StringBuilder(256);
                                NativeDialogCheck.GetWindowText(candidate, title, title.Capacity);
                                if (!title.ToString().Contains("正在使用") && !title.ToString().Contains("in use", StringComparison.OrdinalIgnoreCase)) return true;
                                nativeWindow = candidate; return false;
                            }, IntPtr.Zero);
                            return nativeWindow != IntPtr.Zero || batch.IsCompleted;
                        }, 15000);
                        Check(nativeWindow != IntPtr.Zero && !File.Exists(completed) && File.Exists(locked) && File.Exists(remaining)
                            && !window.OwnedWindows.Any(), "A Windows batch recycles its first file and waits in the native Shell dialog on the locked second file");
                    }
                    finally
                    {
                        if (nativeWindow != IntPtr.Zero) NativeDialogCheck.PostMessage(nativeWindow, 0x0010, IntPtr.Zero, IntPtr.Zero);
                    }
                    WaitUntil(() => { NativeDialogCheck.PumpMessages(); return batch.IsCompleted; }, 15000);
                    Pump(batch);
                    Check(!File.Exists(completed) && File.Exists(locked) && File.Exists(remaining) && !window.OwnedWindows.Any()
                        && Request() == before + 1 && !store.Files.Contains(completed) && store.Files.Contains(locked) && store.Files.Contains(remaining)
                        && grid.SelectedEntries.Select(entry => entry.Location.FilePath).ToHashSet(FileOrdering.PathComparer).SetEquals([locked, remaining]),
                        $"Cancelling a Windows batch stops remaining deletes, refreshes once, updates completed records and keeps both survivors selected without another dialog (files={!File.Exists(completed)}/{File.Exists(locked)}/{File.Exists(remaining)}, dialogs={window.OwnedWindows.Count()}, refresh={Request() - before}, recent={store.Files.Contains(completed)}/{store.Files.Contains(locked)}/{store.Files.Contains(remaining)}, selection={string.Join(',', grid.SelectedEntries.Select(entry => entry.Name))})");
                }
            }
        }
        finally { window.Close(); Dispatcher.UIThread.RunJobs(); }
    }

    private static void CheckManagementUi(string fixture, bool nativeDialog = false)
    {
        var area = Directory.CreateDirectory(Path.Combine(fixture, "management-ui")).FullName;
        var original = Path.Combine(area, "page2.bmp"); var changed = Path.Combine(area, "renamed.bmp");
        File.Copy(Path.Combine(fixture, "dimensions.bmp"), original);
        File.Copy(original, Path.Combine(area, "page1.bmp"));
        // Text can now have a native thumbnail. Use unknown binary content to
        // retain coverage of icon preservation alongside decoded thumbnails.
        // Sort next to renamed.bmp so the icon remains in the same visible row.
        File.WriteAllBytes(Path.Combine(area, "recent.zz"), new byte[] { 0, 1, 2, 3 });
        var store = new RecentFilesStore(Path.Combine(area, "recent.json"));
        var operations = new FileOperations(new TestTrash(Path.Combine(fixture, "ui-trash")), nativeRenameErrorDialogs: false);
        var window = new MainWindow(store, searches: new TestNameSearch(), fileOperations: operations)
            { ShowInTaskbar = false, Opacity = 0, Position = new PixelPoint(-20000, -20000) };
        window.Show(); Layout(window,window.ClientSize.Width,window.ClientSize.Height);
        var type = typeof(MainWindow);
        var flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var open = type.GetMethod("OpenFilePath", flags)!;
        var rename = type.GetMethod("RenameTargetAsync", flags)!;
        var delete = type.GetMethod("DeleteTargetAsync", flags)!;
        void RenameFixture(string source, string name) => Pump((Task)type.GetMethod("RunFileOperationAsync", flags)!.Invoke(window,
            new object?[] { (Func<CancellationToken, Task<FileChange>>)(token => operations.RenameAsync(ContentLocation.Local(source), name, token)), source })!, 15000);
        var target = type.GetMethod("CurrentOperationTarget", flags)!;
        var session = (ReadingSession)type.GetField("reading", flags)!.GetValue(window)!;
        try
        {
            Pump((Task)open.Invoke(window, new object[] { original })!);
            WaitUntil(() => window.FindControl<Image>("PageImage")!.Source is not null);
            var readingTarget = (FileEntry)target.Invoke(window, null)!;
            Pump((Task)rename.Invoke(window, new object[] { readingTarget })!);
            var context = type.GetMethod("ShowFileContextMenu", flags)!;
            var readerArea = window.FindControl<Grid>("ReaderArea")!;
            context.Invoke(window, new object[] { readerArea, readingTarget });
            Check(!readerArea.ContextMenu!.Items.OfType<MenuItem>().Any(item => item.Header as string == "重命名")
                && !window.GetVisualDescendants().OfType<TextBox>().Any(box => box.Name == "RenameInput"),
                "Reading mode has no rename menu or editor even when directly requested");
            readerArea.ContextMenu!.Close();
            window.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.F2 });
            Check(!window.GetVisualDescendants().OfType<TextBox>().Any(box => box.Name == "RenameInput"), "F2 cannot start rename while reading");
            Pump((Task)type.GetMethod("ReturnFromReading", flags)!.Invoke(window, null)!);
            var browseGrid = window.FindControl<FileGrid>("FileList")!;
            browseGrid.Select(((List<FileEntry>)type.GetField("currentEntries", flags)!.GetValue(window)!).Single(entry => entry.Location.FilePath == original));
            Layout(window,window.ClientSize.Width,window.ClientSize.Height);
            void CheckRenameKey(Key key)
            {
                var shortcut = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key };
                browseGrid.RaiseEvent(shortcut);
                var editor = window.GetVisualDescendants().OfType<TextBox>().SingleOrDefault(box => box.Name == "RenameInput");
                Check(shortcut.Handled && editor is not null && browseGrid.IsVisible, $"{key} starts inline rename from the file grid");
                editor!.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
                WaitUntil(() => editor.GetVisualRoot() is null);
            }
            CheckRenameKey(Key.F2);
            if (OperatingSystem.IsMacOS()) CheckRenameKey(Key.Enter);
            var request = (Task)rename.Invoke(window, new[] { target.Invoke(window, null) })!;
            Layout(window,window.ClientSize.Width,window.ClientSize.Height);
            Check(!window.OwnedWindows.Any(), "Rename edits inside the current window without a confirmation dialog");
            var input = window.GetVisualDescendants().OfType<TextBox>().Single(box => box.Name == "RenameInput");
            Check(input.SelectionEnd == "page2".Length && input.SelectionStart == 0, "Rename selects the base filename and preserves the extension by default");
            input.Text = "page1.bmp";
            input.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
            if (OperatingSystem.IsWindows())
            {
                Pump(request, 15000);
                var actual = browseGrid.SelectedEntry!.Location.FilePath;
                Check(actual != original && actual != Path.Combine(area, "page1.bmp") && File.Exists(actual)
                    && Path.GetExtension(actual) == ".bmp" && File.Exists(Path.Combine(area, "page1.bmp")),
                    "Windows Shell resolves rename collisions and returns the actual filename without replacing the existing file");
                RenameFixture(actual, Path.GetFileName(original));
                request = (Task)rename.Invoke(window, new[] { target.Invoke(window, null) })!;
                input = window.GetVisualDescendants().OfType<TextBox>().Single(box => box.Name == "RenameInput");
            }
            else
            {
                WaitUntil(() => !(bool)type.GetField("fileOperationBusy", flags)!.GetValue(window)!);
                Check(!request.IsCompleted && File.Exists(original) && File.Exists(Path.Combine(area, "page1.bmp")) && !input.IsReadOnly,
                    "Non-Windows name collisions retain the inline editor and both original files");
            }
            input.Text = "../invalid.bmp";
            input.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
            Check(!request.IsCompleted && File.Exists(original), "Invalid inline names can be corrected without a confirmation dialog");
            var propertyPanel = window.FindControl<FilePropertiesPanel>("PropertiesPanel")!;
            var holdingProperties = new HoldingSystemProperties();
            typeof(FilePropertiesPanel).GetField("reader", flags)!.SetValue(propertyPanel, new FilePropertyReader(holdingProperties));
            var heldRead = propertyPanel.SelectAsync(readingTarget.Item);
            WaitUntil(() => holdingProperties.Started.Task.IsCompleted);
            var newerRead = propertyPanel.SelectAsync(((List<FileEntry>)type.GetField("currentEntries", flags)!.GetValue(window)!).Single(entry => entry.Name == "page1.bmp").Item);
            input.Text = "renamed.bmp";
            input.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
            try
            {
                Dispatcher.UIThread.RunJobs();
                Check((bool)type.GetField("fileOperationBusy", flags)!.GetValue(window)! && File.Exists(original) && !File.Exists(changed),
                    "Rename waits for older cancelled native metadata reads to release their file locks");
            }
            finally { holdingProperties.Release.TrySetResult(); }
            Pump(request, 15000);
            Check(File.Exists(changed) && !File.Exists(original) && session.Current?.Location.FilePath == changed
                && browseGrid.IsVisible && store.Files.Contains(changed),
                "Browsing rename updates selection, the reading sequence and recent-file paths");
            context.Invoke(window, new object[] { browseGrid, browseGrid.SelectedEntry! });
            Check(!browseGrid.ContextMenu!.Items.OfType<MenuItem>().Any(item => item.Header is string header
                && (header.Contains("撤销") || header.Contains("重做"))), "File menus omit operation undo and redo after rename");
            browseGrid.ContextMenu.Close();
            foreach (var key in new[] { Key.Z, Key.Y })
            {
                var keyEvent = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key,
                    KeyModifiers = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control };
                Check(!(bool)type.GetMethod("HandleFileOperationKey", flags)!.Invoke(window, new object[] { keyEvent })!
                    && File.Exists(changed) && !File.Exists(original), "File operation shortcuts leave rename unchanged");
            }
            Pump((Task)open.Invoke(window, new object[] { changed })!);
            request = (Task)delete.Invoke(window, new[] { target.Invoke(window, null) })!;
            Check(!window.OwnedWindows.Any(), "Delete starts recycling immediately without a confirmation dialog");
            Pump(request, 15000);
            Check(!File.Exists(changed) && session.Current?.Name == "page1.bmp" && !store.Files.Contains(changed),
                "Deleting the current image refreshes the reading sequence and recent records without reopening the missing path");
            File.Copy(Path.Combine(fixture, "dimensions.bmp"), changed);
            Pump((Task)type.GetMethod("ReturnFromReading", flags)!.Invoke(window, null)!, 15000);
            Pump((Task)open.Invoke(window, new object[] { Path.Combine(area, "page1.bmp") })!);
            window.FindControl<MenuItem>("PageLayoutMenu")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            WaitUntil(() => window.FindControl<Image>("SecondPageImage")!.Source is not null);
            Layout(window,window.ClientSize.Width,window.ClientSize.Height);
            var second = window.FindControl<Image>("SecondPageImage")!;
            var secondPoint = second.TranslatePoint(new Point(second.Bounds.Width / 2, second.Bounds.Height / 2), window.FindControl<Grid>("ReaderArea")!)!.Value;
            var secondTarget = (FileEntry)type.GetMethod("ReadingOperationTarget", flags)!.Invoke(window, new object?[] { secondPoint })!;
            Check(secondTarget.Location == session.Pages[session.SpreadEnd].Location, "Double-page context targeting uses the actual pressed image rather than the other page");
            var grid = window.FindControl<FileGrid>("FileList")!;
            window.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
            WaitUntil(() => grid.IsVisible);
            grid.SelectAll();
            context.Invoke(window, new object[] { grid, grid.SelectedEntry! });
            Check(!grid.ContextMenu!.Items.OfType<MenuItem>().Any(item => item.Header as string == "重命名")
                && grid.ContextMenu.Items.OfType<MenuItem>().Single(item => item.Header as string is "移动到回收站" or "移动到废纸篓").IsEnabled,
                "Multi-selection enables deletion while keeping rename restricted to one item");
            grid.ContextMenu!.Close();
            var zipPath = Path.Combine(area, "book.zip"); var renamedZip = Path.Combine(area, "lazycat-renamed.zip");
            using (var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create)) archive.CreateEntryFromFile(changed, "page.bmp");
            typeof(FilePropertiesPanel).GetField("reader", flags)!.SetValue(propertyPanel, new FilePropertyReader());
            Pump((Task)type.GetMethod("RefreshCurrentDirectory", flags)!.Invoke(window, null)!, 15000);
            var zipTarget = ((List<FileEntry>)type.GetField("currentEntries", flags)!.GetValue(window)!).Single(entry => entry.Location.FilePath == zipPath);
            grid.Select(zipTarget); Layout(window,window.ClientSize.Width,window.ClientSize.Height);
            request = (Task)rename.Invoke(window, new object[] { zipTarget })!;
            input = window.GetVisualDescendants().OfType<TextBox>().Single(box => box.Name == "RenameInput");
            input.Text = "lazycat-renamed.zip";
            input.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
            Pump(request, 15000);
            Check(File.Exists(renamedZip) && grid.SelectedEntry?.Location.FilePath == renamedZip,
                "Real ZIP entity rename succeeds from the file grid with native metadata and cover loading enabled");
            RenameFixture(renamedZip, Path.GetFileName(zipPath));
            Pump((Task)open.Invoke(window, new object[] { zipPath })!);
            var containerTarget = (FileEntry)target.Invoke(window, null)!;
            context.Invoke(window, new object[] { readerArea, containerTarget });
            Check(!readerArea.ContextMenu!.Items.OfType<MenuItem>().Any(item => item.Header as string == "重命名"), "Archive reading never offers container rename");
            readerArea.ContextMenu.Close();
            Check(containerTarget.Location.IsLocal && containerTarget.Location.FilePath == zipPath,
                "Archive reading management explicitly targets the real container rather than a writable virtual member");
            Pump((Task)type.GetMethod("ReturnFromReading", flags)!.Invoke(window, null)!);
            var archiveMember = ((List<FileEntry>)type.GetField("currentEntries", flags)!.GetValue(window)!).Single(entry => entry.Name == "page.bmp");
            grid.Select(archiveMember); context.Invoke(window, new object[] { grid, archiveMember });
            window.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.F2 });
            Check(!grid.ContextMenu!.Items.OfType<MenuItem>().Any(item => item.Header as string == "重命名")
                && !window.GetVisualDescendants().OfType<TextBox>().Any(box => box.Name == "RenameInput"),
                "Archive members have no rename menu or F2 editor in browsing mode");
            grid.ContextMenu.Close();
            Pump((Task)open.Invoke(window, new object[] { zipPath })!);
            var run = type.GetMethod("RunFileOperationAsync", flags)!;
            Func<CancellationToken, Task<FileChange>> action = token => operations.RenameAsync(ContentLocation.Local(zipPath), "lazycat-renamed.zip", token);
            Pump((Task)run.Invoke(window, new object?[] { action, null })!, 15000);
            var history = (System.Collections.IEnumerable)type.GetField("navigationHistory", flags)!.GetValue(window)!;
            Check(File.Exists(renamedZip) && session.Source?.FilePath == renamedZip && session.Current?.Location.FilePath == renamedZip
                && history.Cast<object>().All(value => ((ContentLocation)value.GetType().GetProperty("Location")!.GetValue(value)!).FilePath != zipPath),
                "Renaming an open ZIP updates its virtual reading source and never writes the old path back into navigation history");
            action = token => operations.RecycleAsync(ContentLocation.Local(renamedZip), token);
            Pump((Task)run.Invoke(window, new object?[] { action, null })!, 15000);
            Check(!File.Exists(renamedZip) && grid.IsVisible && !window.FindControl<ScrollViewer>("ImageViewer")!.IsVisible,
                "Recycling an open archive returns to its containing folder without opening an unrelated image");
            var gridTarget = ((List<FileEntry>)type.GetField("currentEntries", flags)!.GetValue(window)!).Single(entry => entry.Location.FilePath == changed);
            grid.Select(gridTarget); Layout(window,window.ClientSize.Width,window.ClientSize.Height);grid.RefreshVisibleEntries();
            var loader = (VisibleThumbnailLoader)type.GetField("thumbnailLoader", flags)!.GetValue(window)!;
            try
            {
                WaitUntil(()=>
                {
                    var current=((List<FileEntry>)type.GetField("currentEntries",flags)!.GetValue(window)!).Single(entry=>entry.Location.FilePath==changed);
                    if(!ReferenceEquals(current,gridTarget))
                    {gridTarget=current;grid.Select(gridTarget);Layout(window,window.ClientSize.Width,window.ClientSize.Height);grid.RefreshVisibleEntries();}
                    return !loader.HasPending&&gridTarget.Thumbnail is not null;
                },15000);
            }
            catch(TimeoutException)
            {
                Console.WriteLine($"MANAGEMENT thumbnail: pending={loader.HasPending}, exists={File.Exists(changed)}, thumb={gridTarget.HasThumbnail}, icon={gridTarget.HasSystemIcon}, preview={ContentDisplayIssues.Get(gridTarget.Location,ContentDisplayScope.Preview)}");throw;
            }
            var entriesBefore = (List<FileEntry>)type.GetField("currentEntries", flags)!.GetValue(window)!;
            var pictures = entriesBefore.Where(entry => entry.Thumbnail is not null || entry.SystemIcon is not null)
                .Select(entry => (Entry: entry, Thumbnail: entry.Thumbnail, Icon: entry.SystemIcon)).ToArray();
            Check(pictures.Any(pair => pair.Thumbnail is not null) && pictures.Any(pair => pair.Icon is not null),
                "Deletion failure fixture contains both decoded thumbnails and system icons: "
                + string.Join(", ", entriesBefore.Select(entry => $"{entry.Name}=thumbnail:{entry.HasThumbnail}/icon:{entry.HasSystemIcon}")));
            var offsetBefore = grid.ScrollOffset;
            var cleared = false;
            foreach (var pair in pictures)
                pair.Entry.PropertyChanged += (_, _) =>
                {
                    if (pair.Thumbnail is not null && pair.Entry.Thumbnail is null || pair.Icon is not null && pair.Entry.SystemIcon is null)
                        cleared = true;
                };
            void CheckDeleteFailure(ITrashService trash, string expected)
            {
                type.GetField("fileOperations", flags)!.SetValue(window, new FileOperations(trash));
                var failed = (Task)delete.Invoke(window, new object[] { gridTarget })!;
                WaitUntil(() =>
                {
                    if (OperatingSystem.IsWindows()) NativeDialogCheck.PumpMessages();
                    return window.OwnedWindows.Any() || failed.IsCompleted;
                }, 15000);
                if (!window.OwnedWindows.Any())
                {
                    Pump(failed);
                    throw new Exception("Expected delete failure: " + window.FindControl<TextBlock>("StatusText")!.Text + "; file exists=" + File.Exists(changed));
                }
                var notice = window.OwnedWindows.Single();
                Check(notice.Title == "无法删除" && notice.GetLogicalDescendants().OfType<TextBlock>().Single(text => text.Name == "DeleteErrorText").Text!.Contains(expected),
                    "Delete failure dialog explains the cause: " + expected);
                Check(File.Exists(changed) && ReferenceEquals(entriesBefore, type.GetField("currentEntries", flags)!.GetValue(window))
                    && ReferenceEquals(grid.SelectedEntry, gridTarget) && grid.ScrollOffset == offsetBefore
                    && !cleared && pictures.All(pair => ReferenceEquals(pair.Thumbnail, pair.Entry.Thumbnail) && ReferenceEquals(pair.Icon, pair.Entry.SystemIcon)),
                    "Failed deletion retains entries, selection, scroll, thumbnails and icons without clearing them");
                notice.Close(); Pump(failed, 15000);
                Check(!loader.HasPending && !cleared, "Failure recovery does not reload completed thumbnails or icons");
            }
            CheckDeleteFailure(new FailingTrash(new UnauthorizedAccessException("Access denied")), "权限不足");
            CheckDeleteFailure(new FailingTrash(new IOException("测试磁盘不可用")), "测试磁盘不可用");
            if (OperatingSystem.IsWindows())
            {
                using var externalDeleteLock = new FileStream(changed, FileMode.Open, FileAccess.Read, FileShare.Read);
                CheckDeleteFailure(new PlatformTrashService(nativeErrorDialogs: false), "占用");
            }
            if (OperatingSystem.IsWindows())
            {
                var nativeOperations = new FileOperations();
                type.GetField("fileOperations", flags)!.SetValue(window, nativeOperations);
                using (var externalDeleteLock = new FileStream(changed, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    var failed = (Task)delete.Invoke(window, new object[] { gridTarget })!;
                    var nativeWindow = IntPtr.Zero;
                    WaitUntil(() =>
                    {
                        NativeDialogCheck.PumpMessages();
                        NativeDialogCheck.EnumWindows((candidate, _) =>
                        {
                            NativeDialogCheck.GetWindowThreadProcessId(candidate, out var process);
                            if (process != Environment.ProcessId || !NativeDialogCheck.IsWindowVisible(candidate)) return true;
                            var title = new System.Text.StringBuilder(256);
                            NativeDialogCheck.GetWindowText(candidate, title, title.Capacity);
                            if (!title.ToString().Contains("正在使用") && !title.ToString().Contains("in use", StringComparison.OrdinalIgnoreCase)) return true;
                            nativeWindow = candidate; return false;
                        }, IntPtr.Zero);
                        return nativeWindow != IntPtr.Zero || failed.IsCompleted;
                    }, 15000);
                    Check(nativeWindow != IntPtr.Zero && !window.OwnedWindows.Any(), "Locked deletion uses the actual Windows Shell error window without an application dialog");
                    Check(File.Exists(changed) && !cleared && pictures.All(pair => ReferenceEquals(pair.Thumbnail, pair.Entry.Thumbnail) && ReferenceEquals(pair.Icon, pair.Entry.SystemIcon)),
                        "Native delete error keeps the original file, thumbnail and icon references while awaiting the user");
                    NativeDialogCheck.PostMessage(nativeWindow, 0x0010, IntPtr.Zero, IntPtr.Zero);
                    WaitUntil(() => { NativeDialogCheck.PumpMessages(); return failed.IsCompleted; }, 15000);
                    Pump(failed);
                    Check(!window.OwnedWindows.Any() && File.Exists(changed)
                        && ReferenceEquals(grid.SelectedEntry, gridTarget) && grid.ScrollOffset == offsetBefore && !cleared,
                        "Cancelling native deletion preserves the original view and history without a second error dialog");
                }
                var recycle = (Task)delete.Invoke(window, new object[] { gridTarget })!;
                WaitUntil(() => { NativeDialogCheck.PumpMessages(); return recycle.IsCompleted; }, 15000);
                Pump(recycle);
                Check(!File.Exists(changed) && !window.OwnedWindows.Any(),
                    "Native deletion succeeds without confirmation after the external lock is released");
                File.Copy(Path.Combine(fixture, "dimensions.bmp"), changed);
                Pump((Task)type.GetMethod("RefreshCurrentDirectory", flags)!.Invoke(window, null)!, 15000);
                gridTarget = ((List<FileEntry>)type.GetField("currentEntries", flags)!.GetValue(window)!).Single(entry => entry.Location.FilePath == changed);
                grid.Select(gridTarget); Layout(window,window.ClientSize.Width,window.ClientSize.Height);
            }
            type.GetField("fileOperations", flags)!.SetValue(window, operations);
            var otherPicture = ((List<FileEntry>)type.GetField("currentEntries", flags)!.GetValue(window)!).Single(entry => entry.Name == "page1.bmp");
            loader.SetVisible(new[] { gridTarget });
            var operationEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var releaseOperation = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Func<CancellationToken, Task<FileChange>> delayedFailure = async token =>
            {
                operationEntered.TrySetResult();
                await releaseOperation.Task.WaitAsync(token);
                throw new IOException("Delayed operation test failure");
            };
            var delayedRequest = (Task)run.Invoke(window, new object?[] { delayedFailure, gridTarget.Location.FilePath })!;
            try
            {
                WaitUntil(() => operationEntered.Task.IsCompleted);
                loader.SetVisible(new[] { gridTarget, otherPicture });
                WaitUntil(() => otherPicture.HasThumbnail);
                Check(!delayedRequest.IsCompleted && (bool)type.GetField("fileOperationBusy", flags)!.GetValue(window)!,
                    "An unrelated image decodes and displays while the file operation is still waiting for an error or user decision");
            }
            finally { releaseOperation.TrySetResult(); Pump(delayedRequest); }
            request = (Task)rename.Invoke(window, new object[] { gridTarget })!;
            Layout(window,window.ClientSize.Width,window.ClientSize.Height);
            input = window.GetVisualDescendants().OfType<TextBox>().Single(box => box.Name == "RenameInput");
            Check(input.GetVisualAncestors().Contains(grid) && !window.OwnedWindows.Any(), "Grid rename replaces the selected tile name in place");
            using (var preview = new RenderTargetBitmap(PixelSize.FromSize(window.Bounds.Size,1)))
            { window.Opacity = 1; preview.Render(window); preview.Save(Path.Combine(Path.GetTempPath(), "LazyCat-rename-inline-grid.png")); window.Opacity = 0; }
            input.Text = "cancelled.bmp";
            input.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
            Pump(request);
            Check(File.Exists(changed) && grid.IsVisible && !window.GetVisualDescendants().OfType<TextBox>().Any(box => box.Name == "RenameInput"),
                "Escape cancels inline rename without navigating or changing the file");
            request = (Task)rename.Invoke(window, new object[] { gridTarget })!;
            input = window.GetVisualDescendants().OfType<TextBox>().Single(box => box.Name == "RenameInput");
            input.Text = "grid-renamed.bmp";
            if (nativeDialog && OperatingSystem.IsWindows())
                type.GetField("fileOperations", flags)!.SetValue(window, new FileOperations(new TestTrash(Path.Combine(fixture, "ui-trash-native"))));
            if (OperatingSystem.IsWindows())
            {
                using (var externalLock = new FileStream(changed, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    var renameImages = ((List<FileEntry>)type.GetField("currentEntries", flags)!.GetValue(window)!)
                        .Where(entry => entry.Thumbnail is not null || entry.SystemIcon is not null)
                        .Select(entry => (Entry: entry, Thumbnail: entry.Thumbnail, Icon: entry.SystemIcon)).ToArray();
                    var renameClears = new List<string>();
                    foreach (var pair in renameImages)
                        pair.Entry.PropertyChanged += (_, _) =>
                        {
                            if ((pair.Thumbnail is not null && pair.Entry.Thumbnail is null || pair.Icon is not null && pair.Entry.SystemIcon is null) && renameClears.Count == 0)
                                renameClears.Add(Environment.StackTrace);
                        };
                    var pendingMetadata = new HoldingSystemProperties();
                    typeof(FilePropertiesPanel).GetField("reader", flags)!.SetValue(propertyPanel, new FilePropertyReader(pendingMetadata));
                    _ = propertyPanel.SelectAsync(gridTarget.Item);
                    WaitUntil(() => pendingMetadata.Started.Task.IsCompleted);
                    input.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
                    try
                    {
                        for (var frame = 0; frame < 12; frame++) { Layout(window,window.ClientSize.Width,window.ClientSize.Height); Pump(Task.Delay(20)); }
                        Check(renameImages.Length > 0 && renameClears.Count == 0
                            && renameImages.All(pair => ReferenceEquals(pair.Thumbnail, pair.Entry.Thumbnail) && ReferenceEquals(pair.Icon, pair.Entry.SystemIcon)),
                            "Submitting rename preserves all completed thumbnail/icon references throughout delayed metadata release: " + string.Join("\n", renameClears));
                    }
                    finally { pendingMetadata.Release.TrySetResult(); }
                    if (nativeDialog)
                    {
                        var dialog = IntPtr.Zero;
                        WaitUntil(() =>
                        {
                            NativeDialogCheck.PumpMessages();
                            NativeDialogCheck.EnumWindows((candidate, _) =>
                            {
                                NativeDialogCheck.GetWindowThreadProcessId(candidate, out var process);
                                if (process != Environment.ProcessId || !NativeDialogCheck.IsWindowVisible(candidate)) return true;
                                var title = new System.Text.StringBuilder(256);
                                NativeDialogCheck.GetWindowText(candidate, title, title.Capacity);
                                if (!title.ToString().Contains("正在使用") && !title.ToString().Contains("in use", StringComparison.OrdinalIgnoreCase)) return true;
                                dialog = candidate; return false;
                            }, IntPtr.Zero);
                            return dialog != IntPtr.Zero;
                        }, 15000);
                        NativeDialogCheck.PostMessage(dialog, 0x0010, IntPtr.Zero, IntPtr.Zero);
                        WaitUntil(() => { NativeDialogCheck.PumpMessages(); return request.IsCompleted; }, 15000);
                        Pump(request, 15000); Layout(window,window.ClientSize.Width,window.ClientSize.Height);
                        Check(File.Exists(changed) && !File.Exists(Path.Combine(area, "grid-renamed.bmp"))
                            && !window.GetVisualDescendants().OfType<TextBox>().Any(box => box.Name == "RenameInput")
                            && grid.GetVisualDescendants().OfType<TextBlock>().Any(text => text.Classes.Contains("file-name")
                                && text.Text == "renamed.bmp" && text.IsEffectivelyVisible),
                            "Closing the real native error dialog restores the original filename and exits inline editing");
                        request = (Task)rename.Invoke(window, new object[] { gridTarget })!;
                        input = window.GetVisualDescendants().OfType<TextBox>().Single(box => box.Name == "RenameInput");
                        input.Text = "grid-renamed.bmp";
                    }
                    else
                    {
                        WaitUntil(() => !(bool)type.GetField("fileOperationBusy", flags)!.GetValue(window)!);
                        var error = window.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Name == "RenameError");
                        Check(!request.IsCompleted && error.IsEffectivelyVisible && error.Text!.Contains("占用") && File.Exists(changed),
                            "A real sharing violation shows a visible inline error and keeps the name editable in quiet test mode");
                    }
                }
            }
            input.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
            Pump(request, 15000);
            Check(File.Exists(Path.Combine(area, "grid-renamed.bmp")) && !File.Exists(changed), "Enter commits the grid rename without opening the selected image");
            RenameFixture(Path.Combine(area, "grid-renamed.bmp"), Path.GetFileName(changed));
            var searchInput = window.FindControl<TextBox>("SearchInput")!;
            searchInput.Text = "page";
            WaitUntil(() => (bool)type.GetField("searchView", flags)!.GetValue(window)!);
            var results = (List<FileEntry>)type.GetField("currentEntries", flags)!.GetValue(window)!;
            var searchTarget = results.Single(entry => entry.Name == "page1.bmp"); grid.Select(searchTarget);
            action = token => operations.RenameAsync(searchTarget.Location, "page-renamed.bmp", token);
            Pump((Task)run.Invoke(window, new object?[] { action, null })!, 15000);
            Check(searchInput.Text == "page" && (bool)type.GetField("searchView", flags)!.GetValue(window)!
                && grid.SelectedEntry?.Name == "page-renamed.bmp", "Renaming a search result reruns its query and restores selection at the new path");
        }
        finally { window.Close(); }
    }

    private static void CheckGridCloseout()
    {
        var grid = new FileGrid(); using var owner = new TestWindow(grid); Layout(owner.Window);
        var entries = Enumerable.Range(0, 2000).Select(i => new FileEntry(new ContentItem(
            ContentLocation.Local(Path.Combine(Path.GetTempPath(), $"closeout-check-{i}.jpg")),
            $"{i:0000}-" + new string('长', i % 5 * 20 + 20) + (i % 2 == 0 ? ".jpg" : ".png"), false, i))).ToArray();
        grid.SetEntries(entries); Layout(owner.Window);
        grid.SelectWithModifiers(entries[900], KeyModifiers.None);
        grid.SelectWithModifiers(entries[902], OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control);
        var list = grid.FindControl<ListBox>("RowsList")!;
        var oldRows = list.ItemsSource;
        grid.SetThumbnailSize(ThumbnailSize.Large);
        var sizeWork = grid.LayoutCompletion;
        var inputDuringSize = false;
        Dispatcher.UIThread.Post(() => inputDuringSize = !sizeWork.IsCompleted && ReferenceEquals(oldRows, list.ItemsSource), DispatcherPriority.Input);
        Pump(grid.WaitForLayoutAsync()); Layout(owner.Window);
        Check(inputDuringSize, "Large thumbnail-size preparation yields to input and keeps the previous complete layout until publication");
        Check(grid.SelectedEntries.ToHashSet().SetEquals(new[] { entries[900], entries[902] })
            && entries.All(entry => entry.ThumbnailSide == 256), "Asynchronous size publication preserves multi-selection and updates every tile");
        grid.SetThumbnailSize(ThumbnailSize.Small);
        var obsoleteSize = grid.LayoutCompletion;
        grid.SetThumbnailSize(ThumbnailSize.Medium);
        grid.SetGrouping(ContentGroupField.Type);
        grid.SetGrouping(ContentGroupField.Name);
        grid.SetGrouping(ContentGroupField.Type, true);
        Pump(grid.WaitForLayoutAsync()); Layout(owner.Window);
        Check(obsoleteSize.IsCompleted && entries.All(entry => entry.ThumbnailSide == 190)
            && list.Items.OfType<FileGridRow>().Where(row => row.HasGroupTitle).Select(row => row.GroupTitle)
                .SequenceEqual(new[] { "PNG 文件", "JPG 文件" }), "Rapid size and grouping changes publish only the latest dimensions and group order");
        grid.Select(entries[900]);
        grid.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Down });
        var expectedRow = list.Items.OfType<FileGridRow>().ToList().FindIndex(row => row.Entries.Contains(entries[900]));
        Check(grid.SelectedEntry == list.Items.OfType<FileGridRow>().ElementAt(expectedRow + 1).Entries[0],
            "Indexed keyboard navigation follows the published grouped order");
        var scroll = list.GetVisualDescendants().OfType<ScrollViewer>().First();
        scroll.Offset = default; Layout(owner.Window);
        var presenter = scroll.GetVisualDescendants().OfType<ScrollContentPresenter>().First();
        var anchors = (HashSet<Control>)typeof(ScrollContentPresenter).GetField("_anchorCandidates",
            BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(presenter)!;
        Check(anchors.Count > 0 && anchors.All(presenter.IsVisualAncestorOf),
            "Replacing grid layouts releases detached scroll anchors while retaining current visible anchors");
        var inherited = (List<AvaloniaObject>)typeof(AvaloniaObject).GetField("_inheritanceChildren",
            BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(list)!;
        Check(inherited.OfType<ListBoxItem>().All(list.IsVisualAncestorOf),
            "Retired grid rows leave the list's inheritance tree instead of retaining their full control subtrees");
        var bounds = (Dictionary<FileEntry, Rect>)typeof(FileGrid).GetProperty("TileBoundsSnapshot", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(grid)!;
        var drag = typeof(FileGrid).GetMethod("UpdateDrag", BindingFlags.Instance | BindingFlags.NonPublic)!;
        void Set(string name, object value) => typeof(FileGrid).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(grid, value);
        Set("dragScroll", scroll); Set("dragStart", new Point(80, 100)); Set("contentOrigin", default(Point));
        foreach (var point in new[] { new Point(500, 500), new Point(250, 300), new Point(600, 550) })
        {
            Set("dragPoint", point); drag.Invoke(grid, new object[] { false });
            var rect = new Rect(80, 100, point.X - 80, point.Y - 100);
            var expected = entries.Where(entry => rect.Intersects(bounds[entry])).ToHashSet();
            Check(grid.SelectedEntries.ToHashSet().SetEquals(expected), "Row-limited rectangle selection matches a full geometry scan with variable heights and group headers");
        }
        var events = 0;
        grid.EntrySelectionChanged += (_, _) => events++;
        drag.Invoke(grid, new object[] { false });
        Check(events == 0, "Stationary rectangle updates do not repeat selection notifications");
        typeof(FileGrid).GetMethod("EndDrag", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(grid, null);
        grid.SetThumbnailSize(ThumbnailSize.Small);
        var stale = grid.LayoutCompletion;
        grid.SetEntries(Array.Empty<FileEntry>());
        Pump(stale); Layout(owner.Window);
        Check(list.Items.Count == 0 && grid.SelectedEntry is null && list.GetRealizedContainers().Count() == 0,
            "Replacing the directory cancels pending geometry and cannot republish disposed entries");
        Check(anchors.Count == 0, "Clearing the grid releases all registered row anchors without garbage collection");
        Check(!inherited.OfType<ListBoxItem>().Any(), "Clearing the grid releases row inheritance relationships without garbage collection");
        grid.SetEntries(entries.Take(20).ToArray());
        var toggleGroup = typeof(FileGrid).GetMethod("GroupHeaderClick", BindingFlags.Instance | BindingFlags.NonPublic)!;
        void ToggleGroup(FileGridRow row)
        {
            toggleGroup.Invoke(grid, new object[] { new Button { DataContext = row }, new RoutedEventArgs(Button.ClickEvent) });
            Pump(grid.WaitForLayoutAsync()); Layout(owner.Window);
        }
        foreach (var field in new[] { ContentGroupField.Name, ContentGroupField.Type, ContentGroupField.Modified, ContentGroupField.Size })
        {
            grid.SetGrouping(field); Pump(grid.WaitForLayoutAsync()); Layout(owner.Window);
            var header = list.Items.OfType<FileGridRow>().First(row => row.HasGroupTitle);
            ToggleGroup(header);
            Check(list.Items.OfType<FileGridRow>().Any(row => row.GroupTitle == header.GroupTitle && row.IsCollapsed && row.Entries.Length == 0),
                $"{field} collapse retains an empty header row");
            grid.SelectAll();
            Check(grid.SelectedEntries.Count == list.Items.OfType<FileGridRow>().Sum(row => row.Entries.Length),
                $"{field} select-all excludes collapsed items");
            grid.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Down });
            ToggleGroup(list.Items.OfType<FileGridRow>().First(row => row.GroupTitle == header.GroupTitle));
            Check(list.Items.OfType<FileGridRow>().Sum(row => row.Entries.Length) == 20, $"{field} expansion restores all items");
        }
        grid.SetGrouping(ContentGroupField.None); Pump(grid.WaitForLayoutAsync()); Layout(owner.Window);
        Check(list.Items.OfType<FileGridRow>().All(row => !row.HasGroupTitle), "Ungrouped view has no collapse headers");
        grid.Select(entries[0]);
        Layout(owner.Window);
        var check = grid.GetVisualDescendants().OfType<CheckBox>().First(control => ReferenceEquals(control.DataContext, entries[0]));
        var mark = check.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Path>().Single();
        var markFrame = (Border)mark.Parent!;
        Check(mark.IsEffectivelyVisible && Math.Abs(markFrame.Bounds.Width / 2 - mark.Bounds.Center.X) < 1
            && Math.Abs(markFrame.Bounds.Height / 2 - mark.Bounds.Center.Y) < 1,
            "The checkmark is centered inside its checkbox frame");
        grid.SetEntries(entries);
        grid.SetGrouping(ContentGroupField.Type); Pump(grid.WaitForLayoutAsync()); Layout(owner.Window);
        grid.Select(null);
        var bottomHeader = list.Items.OfType<FileGridRow>().Last(row => row.HasGroupTitle);
        var headerTop = typeof(FileGrid).GetMethod("GroupHeaderViewportTop", BindingFlags.Instance | BindingFlags.NonPublic)!;
        list.ScrollIntoView(list.Items.OfType<FileGridRow>().ToList().IndexOf(bottomHeader)); Layout(owner.Window);
        ToggleGroup(bottomHeader);
        var collapsedTop = (double)headerTop.Invoke(grid, new object[] { bottomHeader.GroupTitle })!;
        Check(grid.SelectedEntry is null && scroll.Offset.Y > 0 && collapsedTop >= -1 && collapsedTop < scroll.Viewport.Height,
            $"Collapsing an unselected group near the end keeps its header visible instead of returning to the top (offset={scroll.Offset.Y}, header={collapsedTop})");
        var beforeExpand = collapsedTop;
        ToggleGroup(list.Items.OfType<FileGridRow>().Last(row => row.HasGroupTitle));
        var expandedTop = (double)headerTop.Invoke(grid, new object[] { bottomHeader.GroupTitle })!;
        Check(Math.Abs(expandedTop - beforeExpand) < 2, "Expanding an unselected group preserves its header viewport position");
        // The anchored header can be partially clipped at the bottom. Bring
        // the whole button into view before exercising its actual hit target.
        owner.Window.Opacity = 1;
        scroll.Offset += new Vector(0, 32);
        Layout(owner.Window);
        var liveHeader = list.GetVisualDescendants().OfType<Button>().First(button => button.Classes.Contains("group-header")
            && button.DataContext is FileGridRow row && row.GroupTitle == bottomHeader.GroupTitle);
        var arrow = liveHeader.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Path>().Single();
        var arrowPoint = arrow.TranslatePoint(new Point(5, 5), owner.Window)!.Value;
        var arrowPointer = new Avalonia.Input.Pointer(191, PointerType.Mouse, true);
        var beforePress = scroll.Offset;
        arrow.RaiseEvent(new PointerPressedEventArgs(arrow, arrowPointer, owner.Window, arrowPoint, 0,
            new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed), KeyModifiers.None, 1));
        Check(!liveHeader.Focusable && scroll.Offset == beforePress, "Pressing the group arrow does not focus or scroll its header before release");
        // Off-screen windows do not reliably have a compositor hit region on
        // either platform. Verify the real button's click handler separately.
        liveHeader.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        owner.Window.Opacity = 0;
        Pump(grid.WaitForLayoutAsync()); Layout(owner.Window);
        Check(list.Items.OfType<FileGridRow>().Any(row => row.GroupTitle == bottomHeader.GroupTitle && row.IsCollapsed),
            "Activating the actual group arrow toggles collapse through the button click event");
        grid.SetEntries(entries);
        var closing = grid.LayoutCompletion;
        owner.Window.Close(); Pump(closing);
        Check(closing.IsCompletedSuccessfully, "Closing during layout cancels preparation without an unobserved cancellation failure");
        foreach (var entry in entries) entry.Dispose();
    }

    private static void Run(bool skipReadingRegressions = false)
    {
        // Native layout is required for effective viewport calculations. The test
        // windows are transparent, offscreen, and excluded from the taskbar.
        AppBuilder.Configure<App>().UsePlatformDetect().SetupWithoutStarting();
        AvaloniaSynchronizationContext.InstallIfNeeded();
        Check(SynchronizationContext.Current is AvaloniaSynchronizationContext, "UI continuations use the dispatcher");
        Application.Current!.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Light;
        CheckGridCloseout();
        CheckFileOperations();
        var grid = new FileGrid();
        using var owner = new TestWindow(grid);
        var picker = new PickerSession();
        var defaultFolder = picker.GetStartLocationAsync(owner.Window.StorageProvider).GetAwaiter().GetResult();
        Check(defaultFolder is not null, "Picker explicitly supplies an accessible default folder");
        picker.Remember(Path.GetTempPath());
        var sessionFolder = picker.GetStartLocationAsync(owner.Window.StorageProvider).GetAwaiter().GetResult();
        Check(Path.GetFullPath(sessionFolder!.TryGetLocalPath()!).TrimEnd(Path.DirectorySeparatorChar) ==
            Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar), "Picker uses the current session location");
        var restartedFolder = new PickerSession().GetStartLocationAsync(owner.Window.StorageProvider).GetAwaiter().GetResult();
        Check(restartedFolder!.TryGetLocalPath() == defaultFolder!.TryGetLocalPath(), "New session discards the previous picker location");
        picker.Remember(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString()));
        Check(picker.GetStartLocationAsync(owner.Window.StorageProvider).GetAwaiter().GetResult()!.TryGetLocalPath() ==
            defaultFolder!.TryGetLocalPath(), "Unavailable session folder falls back to the default");
        var entries = Enumerable.Range(0, 10000).Select(i => new FileEntry(new ContentItem(
            ContentLocation.Local(Path.Combine(Path.GetTempPath(), $"page-{i}.jpg")), $"page-{i}.jpg", false, null))).ToArray();
        IReadOnlyList<FileEntry> visible = Array.Empty<FileEntry>();
        grid.VisibleEntriesChanged += value => visible = value;
        var namePreparation = grid.PrepareNamesAsync(entries, CancellationToken.None);
        var preparationResponsive = false;
        Dispatcher.UIThread.Post(() => preparationResponsive = !namePreparation.IsCompleted, DispatcherPriority.Input);
        Pump(namePreparation);
        Check(preparationResponsive, "Large directory name preparation yields to input before it finishes");
        grid.SetEntries(entries, namePreparation.Result);
        // Settle native window sizing before checking cancellation against its displayed rows.
        Layout(owner.Window);
        using (var cancelledNames = new CancellationTokenSource())
        {
            var pendingNames = grid.PrepareNamesAsync(entries, cancelledNames.Token);
            Dispatcher.UIThread.Post(cancelledNames.Cancel, DispatcherPriority.Input);
            try { Pump(pendingNames); throw new Exception("Name preparation ignored cancellation"); }
            catch (OperationCanceledException) { }
            Check(grid.SelectedEntry is null && grid.FindControl<ListBox>("RowsList")!.Items.Count == 3334,
                "Cancelled name preparation preserves the displayed directory and publishes no partial layout");
        }
        Layout(owner.Window);
        var rows = grid.FindControl<ListBox>("RowsList")!;
        Check(rows.Items.Count == 3334, "Ten thousand entries form virtual rows");
        Console.WriteLine($"Viewport: {rows.GetRealizedContainers().Count()} rows / {visible.Count} entries");
        Check(rows.GetRealizedContainers().Count() is > 0 and < 20, "Only viewport rows create controls");
        Check(visible.Count is > 0 and < 60, "Only viewport entries request thumbnails");
        var compactCoverCount = 0;
        foreach (var viewportSize in new[] { new Size(360, 260), new Size(1920, 1080), new Size(800, 600) })
        {
            grid.SetThumbnailSize(viewportSize.Width == 1920 ? ThumbnailSize.Small : ThumbnailSize.Medium);
            Layout(owner.Window, viewportSize.Width, viewportSize.Height);
            var viewportScroll = rows.GetVisualDescendants().OfType<ScrollViewer>().First();
            var presenter = viewportScroll.GetVisualDescendants().OfType<ScrollContentPresenter>().First();
            var expected = rows.GetRealizedContainers().SelectMany(row => row.GetVisualDescendants().OfType<Grid>())
                .Where(box => box.Classes.Contains("preview-box"))
                .Where(box => box.TranslatePoint(default, presenter) is { } point
                    && new Rect(point, box.Bounds.Size).Intersects(new Rect(presenter.Bounds.Size)))
                .Select(box => (FileEntry)box.DataContext!).ToHashSet();
            Check(expected.SetEquals(visible), $"{viewportSize}: cover requests match actual visible preview boxes");
            Console.WriteLine($"COVER VIEWPORT {viewportSize}: {visible.Count}");
            if (viewportSize.Width == 360) compactCoverCount = visible.Count;
            if (viewportSize.Width == 1920) Check(visible.Count > compactCoverCount, "A larger window requests more visible covers");
        }
        grid.SelectWithModifiers(entries[1], KeyModifiers.None);
        grid.SelectWithModifiers(entries[2], OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control);
        foreach (var size in new[] { ThumbnailSize.Small, ThumbnailSize.Large, ThumbnailSize.Medium })
        {
            grid.SetThumbnailSize(size);
            Layout(owner.Window);
            var side = ThumbnailSizes.Side(size);
            var tile = grid.GetVisualDescendants().OfType<Border>()
                .First(border => border.DataContext is FileEntry && border.Width == side + 16);
            var image = tile.GetVisualDescendants().OfType<Image>().First();
            var item = (Grid)tile.Parent!;
            var checkbox = item.Children.OfType<CheckBox>().Single();
            var box = tile.GetVisualDescendants().OfType<Grid>().Single(control => control.Classes.Contains("preview-box"));
            var checkBounds = new Rect(checkbox.TranslatePoint(default, grid)!.Value, checkbox.Bounds.Size);
            var tileRect = new Rect(tile.TranslatePoint(default, grid)!.Value, tile.Bounds.Size);
            var boxRect = new Rect(box.TranslatePoint(default, grid)!.Value, box.Bounds.Size);
            Check(box.Bounds.Width == side && box.Bounds.Height == side && image.Stretch == Stretch.Uniform
                && item.Margin == new Thickness(8), $"{size} uses a square preview box and wider spacing");
            Check(checkBounds.Right <= tileRect.Left && checkBounds.Right < boxRect.Left
                && !tile.GetVisualDescendants().OfType<CheckBox>().Any(),
                $"{size} reserves an external checkbox column outside the image and selection background");
            Check(grid.SelectedEntries.ToHashSet().SetEquals(new[] { entries[1], entries[2] })
                && rows.GetRealizedContainers().Count() < 20, $"{size} preserves multi-selection and virtualizes rows");
        }
        grid.Select(null);
        var sizeScroll = rows.GetVisualDescendants().OfType<ScrollViewer>().First();
        sizeScroll.Offset = new Vector(0, 2400);
        Layout(owner.Window);
        var sizeBounds = (Dictionary<FileEntry, Rect>)typeof(FileGrid)
            .GetProperty("TileBoundsSnapshot", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(grid)!;
        var sizeAnchor = entries.First(entry => sizeBounds[entry].Bottom > sizeScroll.Offset.Y);
        var anchorOffset = sizeBounds[sizeAnchor].Y - sizeScroll.Offset.Y;
        grid.SetThumbnailSize(ThumbnailSize.Large);
        Layout(owner.Window);
        sizeBounds = (Dictionary<FileEntry, Rect>)typeof(FileGrid)
            .GetProperty("TileBoundsSnapshot", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(grid)!;
        Check(Math.Abs(sizeBounds[sizeAnchor].Y - sizeScroll.Offset.Y - anchorOffset) < 1,
            "Changing thumbnail size without a selection preserves the visible browsing anchor");
        grid.SetThumbnailSize(ThumbnailSize.Medium);
        Layout(owner.Window);
        sizeScroll.Offset = default;
        Layout(owner.Window);
        var firstRow = rows.GetRealizedContainers().OfType<ListBoxItem>().First();
        var labels = firstRow.GetVisualDescendants().OfType<TextBlock>()
            .Where(label => label.DataContext is FileEntry entry && label.Text == entry.Name).ToArray();
        Check(labels.Length == 3 && labels.All(label => label.Bounds.Width > 0 && label.Bounds.Height > 0),
            "All filename labels in a row are laid out");
        var filenameColors = labels.Select(label => (label.Foreground as ISolidColorBrush)?.Color).ToArray();
        ((IPseudoClasses)firstRow.Classes).Set(":pointerover", true);
        Layout(owner.Window);
        Check(filenameColors.All(color => color is { A: > 0 })
            && labels.Select(label => (label.Foreground as ISolidColorBrush)?.Color).SequenceEqual(filenameColors),
            "Hovering a row preserves every filename color");
        Check(firstRow.GetVisualDescendants().OfType<ContentPresenter>().First().Background is ISolidColorBrush { Color.A: 0 },
            "Hovering never paints the entire row");
        grid.Select(entries[1]);
        Layout(owner.Window);
        Check((entries[1].SelectionBackground as ISolidColorBrush)?.Color == Color.Parse("#355F80") &&
            (entries[0].SelectionBackground as ISolidColorBrush)?.Color.A == 0 &&
            (entries[2].SelectionBackground as ISolidColorBrush)?.Color.A == 0,
            "Only the selected tile is highlighted");
        var tileLabelColors = labels.Select(label => (label.Foreground as ISolidColorBrush)?.Color).ToArray();
        firstRow.IsSelected = true;
        Layout(owner.Window);
        Check(labels.Select(label => (label.Foreground as ISolidColorBrush)?.Color).SequenceEqual(tileLabelColors),
            "Container selection cannot override filename colors");
        ((IPseudoClasses)firstRow.Classes).Set(":pointerover", false);
        owner.Window.Width = 600;
        Layout(owner.Window, 600);
        Check(rows.Items.Count == 5000 && grid.SelectedEntry == entries[1], "Resize reflows rows without losing item selection");
        owner.Window.Width = 800;
        Layout(owner.Window);
        grid.Select(entries[9999]);
        Layout(owner.Window);
        Check(visible.Contains(entries[9999]), "Keyboard selection reveals a distant entry");
        Check(rows.GetRealizedContainers().Count() < 20, "Distant navigation retains virtualization");
        grid.IsVisible = false;
        grid.SetEntries(Array.Empty<FileEntry>());
        grid.SetEntries(entries);
        grid.IsVisible = true;
        Layout(owner.Window);
        Console.WriteLine($"Directory switch scroll offset: {grid.ScrollOffset.Y}");
        Check(grid.ScrollOffset.Y == 0, "Replacing a scrolled hidden directory resets the vertical offset to the top");
        grid.RestoreView(Array.Empty<ContentLocation>(), new Vector(0, 5000));
        grid.SetEntries(entries);
        Layout(owner.Window);
        Check(grid.ScrollOffset.Y == 0, "An old pending scroll restoration cannot override a newer directory reset");
        grid.Select(entries[0]);
        Layout(owner.Window);
        var checks = grid.GetVisualDescendants().OfType<CheckBox>().ToArray();
        Check(checks.Length > 0 && checks.Length < 100 && checks.All(check => check.DataContext is FileEntry),
            "Visible tiles expose virtualized selection checkboxes");
        var secondCheck = checks.Single(check => check.DataContext == entries[1]);
        secondCheck.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(grid.SelectedEntries.Count == 2 && entries[0].IsSelected && entries[1].IsSelected,
            "Checkbox adds a file without clearing the existing selection");
        grid.Select(entries[0]);
        var commandModifier = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
        grid.SelectWithModifiers(entries[2], commandModifier);
        Check(grid.SelectedEntries.Count == 2 && !entries[1].IsSelected, "Command click selects nonadjacent files");
        grid.SelectWithModifiers(entries[5], KeyModifiers.Shift);
        Check(grid.SelectedEntries.Select(entry => entry.Name).ToHashSet().SetEquals(entries.Skip(2).Take(4).Select(entry => entry.Name)),
            "Shift selection uses the current anchor and displayed order");
        grid.SelectWithModifiers(entries[5], commandModifier);
        Check(!entries[5].IsSelected && grid.SelectedEntries.Count == 3, "Command click deselects a selected file");
        var selectedBeforeReorder = grid.SelectedEntries.ToHashSet();
        grid.ReorderEntries(entries.Reverse().ToArray());
        Check(grid.SelectedEntries.ToHashSet().SetEquals(selectedBeforeReorder), "Reordering retains all selected files");
        grid.ReorderEntries(entries);
        Layout(owner.Window);
        void DragBox(Point start, Point end, KeyModifiers modifiers = KeyModifiers.None, Control? source = null)
        {
            var pointer = new Avalonia.Input.Pointer(22, PointerType.Mouse, true);
            var rootStart = grid.TranslatePoint(start, owner.Window)!.Value;
            var rootEnd = grid.TranslatePoint(end, owner.Window)!.Value;
            (source ?? grid).RaiseEvent(new PointerPressedEventArgs(source ?? grid, pointer, owner.Window, rootStart, 0,
                new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed), modifiers, 1));
            grid.RaiseEvent(new PointerEventArgs(InputElement.PointerMovedEvent, grid, pointer, owner.Window, rootEnd, 1,
                new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.Other), modifiers));
            grid.RaiseEvent(new PointerReleasedEventArgs(grid, pointer, owner.Window, rootEnd, 2,
                new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.LeftButtonReleased), modifiers, MouseButton.Left));
        }
        grid.Select(entries[0]);
        Layout(owner.Window);
        DragBox(new Point(770, 248), new Point(8, 8));
        Check(grid.SelectedEntries.Count == 3 && grid.SelectedEntries.All(entry => entries.Take(3).Contains(entry)),
            "Reverse mouse rectangle selects the first displayed row and releases capture");
        grid.Select(entries[8]);
        Layout(owner.Window);
        // RevealSelection scrolls the selected row into view; return to the top for this box.
        rows.GetVisualDescendants().OfType<ScrollViewer>().Single().Offset = default;
        Layout(owner.Window);
        DragBox(new Point(770, 248), new Point(8, 8), commandModifier);
        Check(grid.SelectedEntries.Count == 4 && grid.SelectedEntries.Contains(entries[8]),
            "Command rectangle adds intersected files to the original selection");
        Check(!grid.IsSelectingRectangle && !grid.FindControl<Border>("SelectionRectangle")!.IsVisible,
            "Rectangle finishes without leaving an overlay or pointer capture");
        var pressedName = grid.GetVisualDescendants().OfType<TextBlock>().First(label => label.Text == entries[0].Name);
        var nameStart = pressedName.TranslatePoint(new Point(10, 5), grid)!.Value;
        DragBox(nameStart, new Point(600, 8), source: pressedName);
        Check(grid.SelectedEntries.Count == 3 && grid.SelectedEntries.Contains(entries[0]),
            "Rectangle can start on a filename and span neighboring tiles");
        var activationCount = 0;
        grid.EntryActivated += (_, _) => activationCount++;
        void DoubleClickAt(Point point)
        {
            var pointer = new Avalonia.Input.Pointer(23, PointerType.Mouse, true);
            var rootPoint = grid.TranslatePoint(point, owner.Window)!.Value;
            grid.RaiseEvent(new TappedEventArgs(InputElement.DoubleTappedEvent,
                new PointerEventArgs(InputElement.PointerReleasedEvent, grid, pointer, owner.Window, rootPoint, 3,
                    new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.LeftButtonReleased), KeyModifiers.None)));
        }
        DoubleClickAt(nameStart);
        Check(activationCount == 0, "Finishing a rectangle never activates its starting file");
        grid.Select(entries[0]);
        Layout(owner.Window);
        pressedName = grid.GetVisualDescendants().OfType<TextBlock>().First(label => label.Text == entries[0].Name);
        nameStart = pressedName.TranslatePoint(new Point(10, 5), grid)!.Value;
        DragBox(nameStart, nameStart, source: pressedName);
        DoubleClickAt(nameStart);
        Check(activationCount == 1 && grid.SelectedEntry == entries[0], "A stationary double click still opens its target after rectangle support");
        grid.Select(entries[9999]);
        Layout(owner.Window);
        CheckRealizedTiles(rows);
        grid.Select(entries[18]);
        Layout(owner.Window);
        CheckRealizedTiles(rows);
        grid.Select(entries[9999]);
        Layout(owner.Window);
        CheckRealizedTiles(rows);
        Check(true, "Scrolling between full and partial rows keeps unique current file tiles");
        owner.Window.Width = 3460;
        owner.Window.Height = 1550;
        var mixed = Enumerable.Range(0, 83).Select(i => new FileEntry(new ContentItem(
            ContentLocation.Local(Path.Combine(Path.GetTempPath(), $"Tmp{i}.jpg")), $"Tmp{i}.jpg", false, null)))
            .Concat(Enumerable.Range(0, 2).Select(i => new FileEntry(new ContentItem(
                ContentLocation.Local(Path.Combine(Path.GetTempPath(), $"video-{i}.mkv")), $"video-{i}.mkv", false, null)))).ToArray();
        grid.SetEntries(mixed);
        Layout(owner.Window, 3460, 1550);
        var scroll = rows.GetVisualDescendants().OfType<ScrollViewer>().Single();
        for (var pass = 0; pass < 8; pass++)
        {
            var width = pass % 3 == 1 ? 2600 : 3460;
            owner.Window.Width = width;
            Layout(owner.Window, width, 1550);
            scroll.Offset = new Vector(0, pass % 2 == 0 ? scroll.Extent.Height : 0);
            Layout(owner.Window, width, 1550);
            CheckRealizedTiles(rows);
        }
        Check(true, "Directory replacement, repeated scrolling and column changes discard old rows");
        owner.Window.Width = 3460;
        Layout(owner.Window, 3460, 1550);
        grid.Select(mixed[82]);
        Layout(owner.Window, 3460, 1550);
        CheckRealizedTiles(rows);
        var lastRowSelection = rows.GetRealizedContainers().OfType<ListBoxItem>().SelectMany(row => row.GetVisualDescendants())
            .OfType<Border>().Where(tile => tile.Classes.Contains("file-tile") && tile.Classes.Contains("selected")).ToArray();
        Check(lastRowSelection is [var selectedTile] && ReferenceEquals(selectedTile.DataContext, mixed[82])
            && (selectedTile.Background as ISolidColorBrush)?.Color.A > 0,
            "Selecting a file in the last partial row highlights exactly one tile");
        var oneFileFinalCount = rows.Items.OfType<FileGridRow>().First().Entries.Length * 5 + 1;
        grid.SetEntries(mixed.Take(oneFileFinalCount).ToArray());
        grid.Select(mixed[oneFileFinalCount - 1]);
        Layout(owner.Window, 3460, 1550);
        CheckRealizedTiles(rows);
        Check(true, "A one-file final row contains no leftover tiles from a complete row");
        owner.Window.Width = 800;
        owner.Window.Height = 600;
        Layout(owner.Window);
        var longName = string.Concat(Enumerable.Repeat("完整文件名😀_", 20)) + ".jpg";
        var namedEntries = new[]
        {
            new FileEntry(new ContentItem(ContentLocation.Local(Path.Combine(Path.GetTempPath(), longName)), longName, false, 10)),
            new FileEntry(new ContentItem(ContentLocation.Local(Path.Combine(Path.GetTempPath(), "short.jpg")), "short.jpg", false, 20)),
            new FileEntry(new ContentItem(ContentLocation.Local(Path.Combine(Path.GetTempPath(), "notes.txt")), "notes.txt", false, 30))
        };
        grid.SetEntries(namedEntries);
        grid.SetGrouping(ContentGroupField.Type);
        Layout(owner.Window);
        var longLabel = grid.GetVisualDescendants().OfType<TextBlock>().Single(label => label.Text == longName);
        Check(longLabel.TextTrimming == TextTrimming.None && longLabel.Bounds.Height > 42
            && namedEntries[0].TileHeight >= longLabel.Bounds.Height + 202,
            "Long Unicode filenames grow their row and display all wrapped lines without ellipsis");
        Check(rows.Items.OfType<FileGridRow>().Where(row => row.HasGroupTitle).Select(row => row.GroupTitle)
            .SequenceEqual(new[] { "JPG 文件", "TXT 文件" }), "Grouped rows display distinct type headings");
        grid.Select(namedEntries[0]);
        grid.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Down });
        Check(grid.SelectedEntry == namedEntries[2], "Vertical navigation crosses group headers and partial rows");
        var groupedSelection = grid.SelectedEntries.ToHashSet();
        grid.SetGrouping(ContentGroupField.Name);
        Layout(owner.Window);
        Check(grid.SelectedEntries.ToHashSet().SetEquals(groupedSelection), "Changing groups retains selected files");
        grid.SetGrouping(ContentGroupField.Type);
        grid.Select(namedEntries[0]);
        Layout(owner.Window);
        longLabel = grid.GetVisualDescendants().OfType<TextBlock>().Single(label => label.Text == longName);
        var groupedNameStart = longLabel.TranslatePoint(new Point(10, 5), grid)!.Value;
        // Native name ordering can put the Chinese filename in a different column.
        // Drag across the actual neighboring JPG tile rather than assuming its position.
        var shortTile = grid.GetVisualDescendants().OfType<Border>()
            .Single(tile => tile.Width == 206 && ReferenceEquals(tile.DataContext, namedEntries[1]));
        var groupedNameEnd = shortTile.TranslatePoint(new Point(shortTile.Bounds.Width / 2, 5), grid)!.Value;
        Console.WriteLine($"Grouped filename rectangle: {groupedNameStart} -> {groupedNameEnd}");
        DragBox(groupedNameStart, groupedNameEnd, source: longLabel);
        Check(grid.SelectedEntries.Count == 2 && grid.SelectedEntries.Contains(namedEntries[0])
            && grid.SelectedEntries.Contains(namedEntries[1]) && !grid.SelectedEntries.Contains(namedEntries[2]),
            "Rectangle on a long filename respects adaptive rows and group header offsets");
        Layout(owner.Window);
        using (var groupedPreview = new RenderTargetBitmap(new PixelSize(800, 600)))
        {
            groupedPreview.Render(grid);
            groupedPreview.Save(Path.Combine(Path.GetTempPath(), "LazyCat-fullnames-groups-preview.png"));
        }
        grid.SetGrouping(ContentGroupField.None);
        grid.SetEntries(Array.Empty<FileEntry>());
        Layout(owner.Window);
        Check(visible.Count == 0 && grid.SelectedEntry is null, "Empty grid releases visible entries and selection");

        var previewFixture = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "LazyCat-PreviewChecks-" + Guid.NewGuid())).FullName;
        var provider = new BlockingThumbnails();
        using (var loader = new VisibleThumbnailLoader(new ThumbnailService(new ContentSources(new LocalContentSource()), provider)))
        {
            var special = Enumerable.Range(0, 4).Select(i => new FileEntry(new ContentItem(
                ContentLocation.Local(Path.Combine(previewFixture, $"special-{i}.psd")), $"special-{i}.psd", false, null))).ToArray();
            foreach (var entry in special) File.WriteAllBytes(entry.Location.FilePath, Array.Empty<byte>());
            loader.SetVisible(special.Take(3).ToArray());
            WaitUntil(() => provider.Started == 2);
            Check(provider.Started == 2, "Thumbnail concurrency is limited to two jobs");
            loader.SetVisible(new[] { special[3] });
            WaitUntil(() => provider.Started == 3);
            Check(provider.Cancelled == 2 && provider.Peak == 2, "Scrolling cancels obsolete jobs and queued items");
            Pump(loader.PauseAsync());
            Check(provider.Cancelled == 3 && !loader.HasPending, "File-operation pause drains unfinished thumbnail reads and releases their files");
            loader.SetVisible(new[] { special[3] });
            Check(provider.Started == 3, "Paused layouts cannot restart thumbnail reads");
            loader.Resume();
            loader.SetVisible(new[] { special[3] });
            WaitUntil(() => provider.Started == 4);
            provider.Release.TrySetResult(true);
            Pump(Task.Delay(30));
            loader.SetVisible(new[] { special[3] });
            Check(provider.Started == 4, "Resume retries interrupted reads; repeated layouts do not reload a completed thumbnail");
            loader.Dispose();
            loader.SetVisible(special);
            Check(provider.Started == 4, "Window shutdown rejects late viewport callbacks");
            foreach (var entry in special) entry.Dispose();
        }

        var scopedProvider = new BlockingThumbnails();
        var scopedIcons = new InspectingTreeIcons();
        using (var loader = new VisibleThumbnailLoader(new ThumbnailService(new ContentSources(new LocalContentSource()), scopedProvider), scopedIcons))
        {
            var targetPath = Directory.CreateDirectory(Path.Combine(previewFixture, "scoped-operation")).FullName;
            using var targetChild = new FileEntry(new(ContentLocation.Local(Path.Combine(targetPath, "child.psd")), "child.psd", false, null));
            using var sibling = new FileEntry(new(ContentLocation.Local(targetPath + "-sibling.psd"), "sibling.psd", false, null));
            using var arriving = new FileEntry(new(ContentLocation.Local(targetPath + "-arriving.psd"), "arriving.psd", false, null));
            foreach (var entry in new[] { targetChild, sibling, arriving }) File.WriteAllBytes(entry.Location.FilePath, Array.Empty<byte>());
            loader.SetVisible(new[] { targetChild, sibling });
            WaitUntil(() => scopedProvider.Started == 2);
            Pump(loader.PauseAsync(targetPath));
            Check(scopedProvider.Cancelled == 1 && scopedProvider.Started == 2,
                "Scoped pause cancels a target directory's descendant read while leaving a same-prefix sibling running");
            loader.SetVisible(new[] { targetChild, sibling, arriving });
            WaitUntil(() => scopedProvider.Started == 3);
            scopedProvider.Release.TrySetResult(true);
            WaitUntil(() => sibling.HasSystemIcon && arriving.HasSystemIcon);
            Check(!targetChild.HasSystemIcon && scopedProvider.Cancelled == 1,
                "Unrelated pending and newly visible icons finish while the managed target stays paused");
            var siblingIcon = sibling.SystemIcon;
            loader.Resume(); loader.SetVisible(new[] { targetChild, sibling, arriving });
            WaitUntil(() => targetChild.HasSystemIcon);
            Check(scopedProvider.Started == 4 && ReferenceEquals(siblingIcon, sibling.SystemIcon),
                "Resume reloads only the interrupted target and preserves completed sibling icons");
            Pump(loader.PauseAsync(targetPath));
            loader.SetVisible(new[] { arriving });
            Check(sibling.SystemIcon is null && targetChild.SystemIcon is null,
                "Scrolling during a scoped pause still releases offscreen thumbnails and icons");
        }

        var fixture = Path.Combine(Path.GetTempPath(), "LazyCat-UiChecks-" + Guid.NewGuid());
        Directory.CreateDirectory(Path.Combine(fixture, "empty"));
        var deepFolder = Path.Combine(fixture, "多层目录", "含 空格", "阅读目录");
        Directory.CreateDirectory(deepFolder);
        File.WriteAllText(Path.Combine(fixture, "notes.txt"), "fixture");
        File.WriteAllText(Path.Combine(deepFolder, "sample.png"), "damaged image fixture");
        File.WriteAllText(Path.Combine(deepFolder, "sample.mp4"), "unsupported video fixture");
        WritePropertyFixtures(fixture);
        var regressionFailures = new List<Exception>();
        foreach (var regression in skipReadingRegressions ? Array.Empty<Action>() : new Action[]
        {
            () => CheckWindowPreferences(fixture), () => CheckAppearance(fixture),
            () => CheckZipReading(fixture), () => CheckManagementUi(fixture), () => CheckBatchDeletionUi(fixture),
            () => CheckArchiveAdjacentNavigation(fixture), () => CheckDamagedArchive(fixture),
            () => CheckReadingNavigation(fixture), () => CheckReadingModes(fixture),
            () => CheckMixedPages(Directory.CreateDirectory(Path.Combine(fixture, "mixed-regression")).FullName),
            () => CheckReadingZoomModes(fixture), () => CheckReadingRotation(fixture), () => CheckPlayback(fixture),
            () => CheckOriginalTurnPresentation(fixture), () => CheckArchiveTreeScroll(fixture), () => CheckTreePresentation(fixture),
            () => CheckReadingCache(fixture), () => CheckLargeDecodeCoordination(fixture),
            () => CheckPageTurnAnimation(fixture), () => CheckSpineTurnRendering(fixture),
            () => CheckPacedRapidTurns(fixture), () => CheckIntermediateTurnCadence(fixture),
            () => CheckTurnModeMatrix(fixture, checkSorting: false), () => CheckSavedDirectoryMix(fixture),
            () => CheckSingleInputTurn(fixture), () => CheckCachedTurn(fixture),
            () => CheckAtomicSpreadDisplay(fixture), () => CheckThumbnailSizes(fixture)
        })
        {
            try { regression(); }
            catch (Exception error) { regressionFailures.Add(error); Console.Error.WriteLine("REGRESSION FAILURE: " + error); }
        }
        if (OperatingSystem.IsMacOS())
        {
            CheckMacPackages(fixture);
            CheckTreeIconRequests(fixture);
        }
        CheckFolderTreeExpansion(fixture);
        CheckVirtualFolderTree();
        CheckFileProperties(fixture);
        var historyStore = new RecentFilesStore(Path.Combine(fixture, "recent-files.json"));
        var sortStore = new SortSettingsStore(Path.Combine(fixture, "sort-settings.json"));
        var window = new MainWindow(historyStore, sortStore);
        window.ShowInTaskbar = false;
        window.Opacity = 0;
        window.Position = new PixelPoint(-20000, -20000);
        window.Show();
        try
        {
            if (OperatingSystem.IsMacOS()) CheckMacMenusAndLocations(window);
            CheckSystemIcons(fixture);
            CheckPlatformFileLocations(fixture);
            Check(string.IsNullOrEmpty(window.FindControl<BreadcrumbBar>("CurrentPath")!.Text)
                && !window.FindControl<FileGrid>("FileList")!.IsVisible && window.FindControl<StackPanel>("WelcomePanel")!.IsVisible,
                "Startup begins on the welcome screen without a selected directory");
            var readerBackground = ((ISolidColorBrush)window.FindResource(window.ActualThemeVariant, "LazyCatReaderBrush")!).Color;
            Check((window.FindControl<Grid>("ReaderArea")!.Background as ISolidColorBrush)?.Color == readerBackground,
                "Preview area uses the active theme's reading background");
            var mainMenu = window.FindControl<Menu>("MainMenu")!;
            Check(mainMenu.Items.OfType<MenuItem>().Select(item => item.Header as string).SequenceEqual(
                new[] { "文件(_F)", "查看(_V)", "缩放(_S)", "帮助(_H)" }),
                "The in-window menu contains File, View, Zoom and Help");
            if (OperatingSystem.IsWindows())
            {
                var help = mainMenu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "帮助(_H)"));
                var helpItems = help.Items.OfType<MenuItem>().ToArray();
                Check(helpItems.Select(item => item.Header as string).SequenceEqual(new[] { "赏赞", "版本说明" }),
                    "The Windows Help menu contains only appreciation and version entries");
                helpItems[0].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                WaitUntil(() => window.OwnedWindows.OfType<Window>().Any(dialog => dialog.Title == "赏赞"));
                var appreciation = window.OwnedWindows.OfType<Window>().Single(dialog => dialog.Title == "赏赞");
                Check(appreciation.Content is StackPanel { Children.Count: 1 } artwork
                    && artwork.Children[0] is Image { Source: Bitmap bitmap, Stretch: Stretch.Uniform }
                    && bitmap.PixelSize.Width > 0 && bitmap.PixelSize.Height > 0,
                    "Appreciation shows the embedded image at its original aspect ratio without a content button");
                appreciation.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
                WaitUntil(() => !appreciation.IsVisible);
                helpItems[1].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                WaitUntil(() => window.OwnedWindows.OfType<Window>().Any(dialog => dialog.Title == "版本说明"));
                var version = window.OwnedWindows.OfType<Window>().Single(dialog => dialog.Title == "版本说明");
                Check(version.Content is StackPanel { Children.Count: 1 } branding && branding.Children[0] is ProductBrand,
                    "The Windows version dialog still shows the shared product brand");
                version.Close();
            }
            int MenuDepth(MenuItem item) => 1 + item.Items.OfType<MenuItem>().Select(MenuDepth).DefaultIfEmpty(0).Max();
            Check(mainMenu.Items.OfType<MenuItem>().Max(MenuDepth) <= 3, "Menus stay within three levels");
            Check(window.FindControl<MenuItem>("SpaceAnalysisMenu") is null, "Space analysis is removed from the reading application");
            var navigation = window.FindControl<Grid>("NavigationBar")!;
            Check(navigation.Parent == window.FindControl<Grid>("ContentGrid")!.Parent && DockPanel.GetDock(navigation) == Dock.Top,
                "Navigation sits above both sidebar and reading area");
            Check(window.FindControl<TextBox>("SearchInput") is not null
                && navigation.GetVisualDescendants().OfType<Button>().All(button => button.Content as string != "刷新")
                && !window.FindControl<TextBox>("SearchInput")!.IsEnabled
                && window.FindControl<Button>("SearchButton") is null,
                "Navigation exposes only an automatic search input, disabled until a directory is opened");
            Check(!window.FindControl<Button>("PageJumpButton")!.IsEnabled, "Startup disables commands without content");
            var readerArea = window.FindControl<Grid>("ReaderArea")!;
            void RightClick(Control source, Point? rootPosition = null)
            {
                var pointer = new Avalonia.Input.Pointer(1, PointerType.Mouse, true);
                source.RaiseEvent(new PointerPressedEventArgs(source, pointer,
                    window, rootPosition ?? new Point(500, 150), 0,
                    new PointerPointProperties(RawInputModifiers.RightMouseButton, PointerUpdateKind.RightButtonPressed),
                    KeyModifiers.None, 1));
                source.RaiseEvent(new PointerReleasedEventArgs(source, pointer, window, rootPosition ?? new Point(500, 150), 1,
                    new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.RightButtonReleased), KeyModifiers.None, MouseButton.Right)
                    { Handled = true });
            }
            RightClick(window.FindControl<StackPanel>("WelcomePanel")!);
            Check(readerArea.ContextMenu?.IsOpen == true
                && readerArea.ContextMenu.Items.OfType<MenuItem>().Select(item => item.Header as string).SequenceEqual(
                    OperatingSystem.IsMacOS() ? new[] { "刷新", "缩略图大小", "分组", "排序" } : new[] { "缩略图大小", "分组", "排序" }),
                "The welcome menu offers Refresh first when the platform can refresh locations");
            readerArea.ContextMenu!.Close();
            for (var repeat = 0; repeat < 12; repeat++)
            {
                RightClick(readerArea);
                Check(readerArea.ContextMenu?.IsOpen == true, "Repeated blank right release opens one menu even when already handled");
            }
            readerArea.ContextMenu!.Close();
            var content = window.FindControl<Grid>("ContentGrid")!;
            content.ColumnDefinitions[0].Width = new GridLength(380);
            Layout(window);
            var propertyPanel = window.FindControl<FilePropertiesPanel>("PropertiesPanel")!;
            Check(window.FindControl<MenuItem>("PropertiesFieldsMenu") is null
                && !window.FindControl<Menu>("MainMenu")!.GetLogicalDescendants().OfType<MenuItem>().Any(item => item.Header as string == "跳转"),
                "Menus omit custom property settings and the jump submenu");
            var propertiesSidebar = window.FindControl<DockPanel>("PropertiesSidebar")!;
            var sidebarHost = window.FindControl<Grid>("SidebarHost")!;
            var propertiesCard = window.FindControl<Border>("PropertiesCard")!;
            Check(propertiesSidebar.Parent == propertiesCard && propertiesCard.Parent == sidebarHost
                && Grid.GetRow(propertiesCard) == 0 && content.ColumnDefinitions.Count == 3
                && propertiesCard.TranslatePoint(default, content)!.Value.X < readerArea.TranslatePoint(default, content)!.Value.X
                && propertyPanel.Bounds.Height > 0 && propertyPanel.Bounds.Width > 0,
                "Properties occupy an independent bottom card inside the unified left sidebar");
            var sidebarToggle = window.FindControl<Button>("SidebarExpandButton")!;
            void ToggleSidebar() => sidebarToggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            ToggleSidebar();
            Layout(window);
            Check(!sidebarHost.IsVisible && content.ColumnDefinitions[0].ActualWidth == 52
                && window.FindControl<Border>("SidebarRail")!.IsEffectivelyVisible,
                "Hiding content preserves the permanent navigation rail");
            ToggleSidebar(); Layout(window);
            Check(content.ColumnDefinitions[0].Width.Value == 380, "Sidebar toggle preserves the adjusted session width");
            var propertiesToggle = window.FindControl<Button>("SidebarPropertiesButton")!;
            for (var mask = 0; mask < 4; mask++)
            {
                var expanded = (mask & 1) != 0;
                var properties = (mask & 2) != 0;
                if (!sidebarHost.IsVisible) ToggleSidebar();
                if (propertyPanel.IsVisible != properties) propertiesToggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if (!expanded) ToggleSidebar();
                Layout(window);
                Check(sidebarHost.IsVisible == expanded && propertiesSidebar.IsVisible == (expanded && properties)
                    && content.ColumnDefinitions[0].ActualWidth == (expanded ? 380 : 52)
                    && Avalonia.Automation.AutomationProperties.GetName(sidebarToggle) == (expanded ? "收起侧边栏面板" : "展开侧边栏面板")
                    && propertiesToggle.Classes.Contains("active") == (expanded && properties)
                    && navigation.IsEffectivelyVisible,
                    $"Sidebar buttons preserve the rail, width and state (mask={mask})");
            }
            var open = typeof(MainWindow).GetMethod("OpenDirectory", BindingFlags.NonPublic | BindingFlags.Instance,
                null, new[] { typeof(string), typeof(string) }, null)!;
            var tree = window.FindControl<VirtualFolderTree>("FolderTree")!;
            // Register a known parent on Mac, where unfamiliar folders become direct sidebar roots.
            Pump((Task)open.Invoke(window, new object?[] { fixture, null })!);
            Pump((Task)open.Invoke(window, new object?[] { deepFolder, Path.Combine(deepFolder, "sample.png") })!);
            Check(window.FindControl<TextBox>("SearchInput")!.Watermark as string == "在 阅读目录 中搜索",
                "Search watermark uses the current directory name even during reading");
            Layout(window);
            Check(tree.SelectedItem is FolderNode selectedFolder && selectedFolder.Location.FilePath == deepFolder,
                "Opening a file selects its containing folder in the tree");
            var treeItem = tree.GetVisualDescendants().OfType<ListBoxItem>()
                .FirstOrDefault(item => ReferenceEquals(item.DataContext, tree.SelectedItem));
            Check(treeItem is not null && tree.VisibleRowCount > 1 && ((FolderNode)treeItem.DataContext!).TreeDepth > 0,
                "Deep folder ancestors expand and the selected folder has a visible container");
            Check(window.FindControl<ScrollViewer>("ImageViewer")!.IsVisible,
                "Programmatic tree selection does not reopen the directory and discard reading mode");

            var oldOpen = (Task)open.Invoke(window, new object?[] { deepFolder, null })!;
            var latestOpen = (Task)open.Invoke(window, new object?[] { fixture, null })!;
            Pump(Task.WhenAll(oldOpen, latestOpen));
            Check(tree.SelectedItem is FolderNode latestFolder && latestFolder.Location.FilePath == fixture,
                "Rapid directory changes keep the latest tree selection");
            var fileGrid = window.FindControl<FileGrid>("FileList")!;
            Layout(window);
            using (var menuPreview = new RenderTargetBitmap(new PixelSize((int)window.ClientSize.Width, (int)window.ClientSize.Height)))
            {
                menuPreview.Render((Control)window.Content!);
                menuPreview.Save(Path.Combine(Path.GetTempPath(), "LazyCat-menu-preview.png"));
            }
            fileGrid.Focus();
            var selectAll = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.A,
                KeyModifiers = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control };
            fileGrid.RaiseEvent(selectAll);
            Check(selectAll.Handled, "Select All keyboard shortcut remains available without the Edit menu");
            Check(fileGrid.SelectedEntries.Count > 1 && !window.FindControl<MenuItem>("ReadingViewMenu")!.IsEnabled,
                "Select All selects the directory and disables ambiguous multi-file opening");
            var status = window.FindControl<TextBlock>("StatusText")!;
            Check(status.Text!.Contains("个文件夹") && status.Text.Contains("个文件")
                && status.Text.Contains($"已选中 {fileGrid.SelectedEntries.Count} 个项目") && !status.Text.Contains(fixture),
                "Browsing status shows directory totals and selection count without duplicating paths or file properties");
            var selectedItem = fileGrid.SelectedEntry!;
            var context = typeof(MainWindow).GetMethod("ShowFileContextMenu", BindingFlags.NonPublic | BindingFlags.Instance)!;
            context.Invoke(window, new object?[] { fileGrid, selectedItem });
            Check(!fileGrid.ContextMenu!.Items.OfType<MenuItem>().Any(item => item.Header as string == "打开")
                && fileGrid.ContextMenu.Items.OfType<MenuItem>().Any(item => item.Header as string == "刷新" && item.IsEnabled)
                && !fileGrid.ContextMenu.Items.OfType<MenuItem>().Any(item => item.Header as string == "打包至…")
                && fileGrid.ContextMenu.Items.OfType<MenuItem>().Any(item => item.Header as string == "移动到..." && item.IsEnabled),
                "Item context exposes direct move with multi-selection safety and removes the redundant packing placeholder");
            fileGrid.ContextMenu.Close();

            var refresh = typeof(MainWindow).GetMethod("RefreshCurrentDirectory", BindingFlags.NonPublic | BindingFlags.Instance)!;
            var fileEntries = (List<FileEntry>)typeof(MainWindow).GetField("currentEntries", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(window)!;
            var selectedForRefresh = fileEntries.Where(entry => !entry.IsDirectory).Take(2).ToArray();
            fileGrid.Select(selectedForRefresh[0]);
            fileGrid.SelectWithModifiers(selectedForRefresh[1], OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control);
            var refreshLocations = fileGrid.SelectedEntries.Select(entry => entry.Location).ToHashSet();
            fileGrid.RestoreView(refreshLocations, new Vector(0, 150));
            Layout(window);
            var offsetBeforeRefresh = fileGrid.ScrollOffset;
            var currentTreeNode = (FolderNode)tree.SelectedItem!;
            currentTreeNode.IsExpanded = true;
            Pump(currentTreeNode.LoadChildrenAsync());
            File.WriteAllText(Path.Combine(fixture, "fresh-visible.txt"), "new metadata");
            Directory.CreateDirectory(Path.Combine(fixture, "fresh-folder"));
            Pump((Task)refresh.Invoke(window, null)!);
            Layout(window);
            fileEntries = (List<FileEntry>)typeof(MainWindow).GetField("currentEntries", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(window)!;
            Console.WriteLine($"Refresh diagnostics: new file={fileEntries.Any(entry => entry.Name == "fresh-visible.txt")}; " +
                $"original node={currentTreeNode.Location.FilePath}, children={string.Join(',', currentTreeNode.Children.Select(node => node.Name))}; " +
                $"selected node={(tree.SelectedItem as FolderNode)?.Location.FilePath}, retained={ReferenceEquals(currentTreeNode, tree.SelectedItem)}");
            Check(fileEntries.Any(entry => entry.Name == "fresh-visible.txt") && currentTreeNode.Children.Any(node => node.Name == "fresh-folder"),
                "Complete refresh reloads grid entries and cached tree children");
            Check(fileGrid.SelectedEntries.Select(entry => entry.Location).ToHashSet().SetEquals(refreshLocations)
                && Math.Abs(fileGrid.ScrollOffset.Y - offsetBeforeRefresh.Y) < 1 && fileGrid.IsVisible,
                "Complete refresh retains multi-selection, grid scroll and browsing mode");
            selectedItem = fileEntries.Single(entry => entry.Location == selectedItem.Location);
            fileGrid.Select(fileEntries.Single(entry => entry.Location == selectedForRefresh[0].Location));
            fileGrid.Select(selectedItem);
            Check(fileGrid.SelectedEntries.Count == 1,
                "Single selection replaces the previous Select All selection");
            Check(status.Text!.Contains("已选中 1 个项目") && !status.Text.Contains(selectedItem.Name)
                && !status.Text.Contains("双击") && !status.Text.Contains("Enter"),
                "Single selection reports a count rather than file details or repeated instructions");
            var selectionStatus = status.Text;
            propertiesToggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(status.Text == selectionStatus, "Hiding properties does not move file details into the status bar");
            propertiesToggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            fileGrid.Select(null);
            Check(!status.Text!.Contains("已选中") && status.Text.Contains("个文件夹"),
                "Clearing selection restores directory totals instead of leaving stale selected-file status");
            context.Invoke(window, new object?[] { fileGrid, null });
            Check(fileGrid.ContextMenu!.Items.OfType<MenuItem>().Any(item => item.Header as string == "刷新" && item.IsEnabled),
                "Blank context retains working Refresh");
            fileGrid.ContextMenu.Close();

            var openFile = typeof(MainWindow).GetMethod("OpenFilePath", BindingFlags.NonPublic | BindingFlags.Instance)!;
            var unsupported = (Task)openFile.Invoke(window, new object[] { Path.Combine(deepFolder, "sample.mp4") })!;
            Pump(unsupported);
            if (OperatingSystem.IsWindows())
                WaitUntil(() => window.FindControl<ContentControl>("VideoContainer")!.Content is WindowsMediaPreviewHost
                    { Error: not null, Content: Grid { Children.Count: > 0 } fallback } && fallback.IsEffectivelyVisible, 20000);
            else
                WaitUntil(() => FilePlaceholderPages.FileName(window.FindControl<Image>("PageImage")!.Source as Bitmap) == "sample.mp4");
            Check(!window.OwnedWindows.Any(), "Unsupported local video displays its icon without a modal dialog");
            Check(tree.SelectedItem is FolderNode videoFolder && videoFolder.Location.FilePath == deepFolder
                && window.FindControl<FileGrid>("FileList")!.SelectedEntry?.Name == "sample.mp4",
                "Unsupported files still locate and select the file in its folder");
            typeof(MainWindow).GetMethod("ShowFolderView", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, null);
            Check(!window.FindControl<ScrollViewer>("ImageViewer")!.IsVisible,
                "Returning from an unsupported icon page keeps folder browsing available");

            Pump((Task)open.Invoke(window, new object?[] { Path.Combine(fixture, "empty"), null })!);
            Check(window.FindControl<TextBox>("SearchInput")!.Watermark as string == "在 empty 中搜索",
                "Switching directories updates the search watermark");
            Check(tree.SelectedItem is FolderNode emptyFolder && emptyFolder.Location.FilePath == Path.Combine(fixture, "empty"),
                "Opening an empty folder also locates the tree");
            RightClick(readerArea);
            Check(readerArea.ContextMenu?.IsOpen == true
                && readerArea.ContextMenu.Items.OfType<MenuItem>().Single(item => item.Header as string == "刷新").IsEnabled,
                "Right-clicking outside the grid in an open empty directory offers Refresh");
            readerArea.ContextMenu!.Close();
            Layout(window);
            foreach (var point in new[] { new Point(1, 1), new Point(10, 10), new Point(readerArea.Bounds.Width - 2, 10),
                new Point(10, readerArea.Bounds.Height - 2), new Point(readerArea.Bounds.Width / 2, readerArea.Bounds.Height / 2) })
            {
                var hit = readerArea.InputHitTest(point) as Control ?? readerArea;
                var position = readerArea.TranslatePoint(point, window)!.Value;
                RightClick(hit, position);
                Check(readerArea.ContextMenu?.IsOpen == true, "Hit-tested empty directory margins and interior open the context menu");
                readerArea.ContextMenu!.Close();
            }
            var path = window.FindControl<BreadcrumbBar>("CurrentPath")!;
            var key = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Back };
            path.RaiseEvent(key);
            var timeout = Stopwatch.StartNew();
            while (path.Text != fixture && timeout.ElapsedMilliseconds < 5000)
            { Dispatcher.UIThread.RunJobs(); Thread.Sleep(1); }
            Check(key.Handled && path.Text == fixture, "Global Backspace navigates from an empty folder");
            WaitUntil(() => tree.SelectedItem is FolderNode parentFolder && parentFolder.Location.FilePath == fixture);
            Check(window.FindControl<FileGrid>("FileList")!.SelectedEntry?.Name == "empty",
                "Parent navigation synchronizes the tree and retains the previous folder selection");
            window.FindControl<StackPanel>("WelcomePanel")!.IsVisible = true;
            var escape = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape };
            path.RaiseEvent(escape);
            Check(escape.Handled && !window.FindControl<StackPanel>("WelcomePanel")!.IsVisible,
                "Global Escape dismisses help without images");
            Pump((Task)open.Invoke(window, new object?[] { fixture, Path.Combine(fixture, "dimensions.bmp") })!);
            var actualProperties = propertyPanel.FindControl<ItemsControl>("PropertyRows")!;
            WaitUntil(() => actualProperties.Items.OfType<PropertyRow>().Any(row => row.Field == PropertyField.PixelDimensions && row.Value == "2 × 3 像素"));
            Check(window.FindControl<FileGrid>("FileList")!.SelectedEntry?.Name == "dimensions.bmp",
                "Reading a selected image updates the properties and retains its grid selection");
            WaitUntil(() => window.FindControl<Image>("PageImage")!.Source is not null);
            Check(status.Text == "阅读中" && window.FindControl<Border>("ReadingFooter")!.IsVisible,
                "Reading status does not duplicate the filename, image dimensions or footer page number");
            var readingSession = (ReadingSession)typeof(MainWindow).GetField("reading", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(window)!;
            var pageBeforeSort = readingSession.Current!.Location;
            File.Copy(Path.Combine(fixture, "dimensions.bmp"), Path.Combine(fixture, "reading-added.bmp"));
            Pump((Task)refresh.Invoke(window, null)!);
            Check(window.FindControl<ScrollViewer>("ImageViewer")!.IsVisible && readingSession.Current?.Location == pageBeforeSort
                && readingSession.Pages.All(page => page.Name != "reading-added.bmp"),
                "Refresh during local reading preserves the established page sequence and active file");
            WaitUntil(() => !window.FindControl<Border>("ReadingLoadingIndicator")!.IsVisible);
            var orderBeforeSort = readingSession.Pages.Select(page => page.Name).ToArray();
            var sortMenu = window.FindControl<MenuItem>("SortMenu")!;
            sortMenu.Items.OfType<MenuItem>().Single(item => item.Header as string == "降序").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Check(readingSession.Current?.Location == pageBeforeSort && readingSession.Pages.Select(page => page.Name).SequenceEqual(orderBeforeSort.Reverse()),
                "Sorting during reading retains the current file and changes page order");
            Check(window.FindControl<Border>("ReadingFooter")!.IsVisible
                && window.FindControl<TextBlock>("PageNumberText")!.Text == $"页码：{readingSession.Index + 1} / {readingSession.Pages.Count}",
                "Reading footer displays the updated page index after sorting");
            sortMenu.Items.OfType<MenuItem>().Single(item => item.Header as string == "升序").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            var groupMenu = window.FindControl<MenuItem>("GroupMenu")!;
            groupMenu.Items.OfType<MenuItem>().Single(item => item.Header as string == "类型").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Check(readingSession.Current?.Location == pageBeforeSort && fileGrid.GroupField == ContentGroupField.Type,
                "View grouping changes display and reading order without changing the current file");
            groupMenu.Items.OfType<MenuItem>().Single(item => item.Header as string == "降序").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Check(fileGrid.GroupDescending && readingSession.Current?.Location == pageBeforeSort
                && ((ContentSortOptions)typeof(MainWindow).GetField("sortOptions", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(window)!).Descending == false,
                "Group descending is independent of file sorting and preserves the current reading file");
            groupMenu.Items.OfType<MenuItem>().Single(item => item.Header as string == "升序").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            groupMenu.Items.OfType<MenuItem>().Single(item => item.Header as string == "不分组").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Layout(window);
            var sidebar = window.FindControl<DockPanel>("PropertiesSidebar")!;
            var footerTestWidth = window.Width;
            window.Width = 1200; Layout(window, 1200, 600);
            using (var readingPreview = new RenderTargetBitmap(new PixelSize((int)window.ClientSize.Width, (int)window.ClientSize.Height)))
            {
                Check(window.FindControl<Border>("ReadingFooter")!.Bounds.Height <= 30
                    && window.FindControl<TextBox>("PageJumpInput")!.Bounds.Height == 24,
                    "Compact reading footer uses a 30-pixel row with 24-pixel controls when space permits");
                readingPreview.Render((Control)window.Content!);
                readingPreview.Save(Path.Combine(Path.GetTempPath(), "LazyCat-reading-footer-preview.png"));
            }
            window.Width = footerTestWidth; Layout(window);
            using (var preview = new RenderTargetBitmap(new PixelSize((int)sidebar.Bounds.Width, (int)sidebar.Bounds.Height)))
            {
                preview.Render(sidebar);
                preview.Save(Path.Combine(Path.GetTempPath(), "LazyCat-properties-preview.png"));
            }
            var pendingSort = typeof(MainWindow).GetField("sortCancellation", BindingFlags.NonPublic | BindingFlags.Instance)!;
            WaitUntil(() => pendingSort.GetValue(window) is null && window.CanLeaveReader);
            var nextFile = readingSession.Pages[readingSession.Index + 1].Name;
            var nextPage = typeof(MainWindow).GetMethod("Move", BindingFlags.NonPublic | BindingFlags.Instance)!;
            nextPage.Invoke(window, new object[] { 1 });
            WaitUntil(() => actualProperties.Items.OfType<PropertyRow>().Any(row => row.Field == PropertyField.Name && row.Value == nextFile));
            Check(readingSession.Current?.Name == nextFile && fileGrid.SelectedEntry?.Name == nextFile,
                "Page navigation keeps the property section and file selection synchronized");
            var pageInput = window.FindControl<TextBox>("PageJumpInput")!;
            var session = (ReadingSession)typeof(MainWindow).GetField("reading", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(window)!;
            var cover = window.FindControl<Button>("FirstPageButton")!;
            var backCover = window.FindControl<Button>("LastPageButton")!;
            Check(cover.Content as string == "封面" && backCover.Content as string == "封底"
                && cover.Parent is StackPanel footer && footer.Orientation == Avalonia.Layout.Orientation.Horizontal
                && footer.Children.IndexOf(cover) < footer.Children.IndexOf(window.FindControl<TextBlock>("PageNumberText")!)
                && footer.Children.IndexOf(backCover) > footer.Children.IndexOf(window.FindControl<Button>("PageJumpButton")!),
                "Cover and back-cover controls surround the inline page and jump controls");
            WaitUntil(() => (bool)typeof(MainWindow).GetProperty("CanLeaveReader", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(window)!);
            backCover.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            WaitUntil(() => session.Index == session.Pages.Count - 1 && !backCover.IsEnabled);
            Check(session.Index == session.Pages.Count - 1 && !backCover.IsEnabled, "Back cover jumps to the last page and disables at the boundary");
            WaitUntil(() => (bool)typeof(MainWindow).GetProperty("CanLeaveReader", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(window)!);
            cover.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            WaitUntil(() => session.Index == 0 && !cover.IsEnabled);
            Check(session.Index == 0 && !cover.IsEnabled, "Cover jumps to the first page and disables at the boundary");
            WaitUntil(() => (bool)typeof(MainWindow).GetProperty("CanLeaveReader", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(window)!);
            var beforeInvalid = session.Index;
            pageInput.Text = "0";
            window.FindControl<Button>("PageJumpButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(session.Index == beforeInvalid && window.FindControl<TextBlock>("PageJumpError")!.IsVisible && !window.OwnedWindows.Any(),
                "Inline jump rejects invalid pages without opening a dialog or changing the page");
            pageInput.Text = "1";
            pageInput.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
            WaitUntil(() => fileGrid.SelectedEntry?.Name == session.Pages[0].Name);
            Check(session.Index == 0 && !window.OwnedWindows.Any(), "Inline Enter jumps to the requested page without a dialog");
            var editBack = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Back };
            pageInput.RaiseEvent(editBack);
            Check(session.Source == ContentLocation.Local(fixture), "Backspace in the page input does not navigate folders");
            sortMenu.Items.OfType<MenuItem>().Single(item => item.Header as string == "文件夹参与排序").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Check(sortStore.LoadMixDirectories(), "Folder mixing choice persists independently of other sorting fields");
            Check(historyStore.Files.Count == 1 && historyStore.Files[0].EndsWith("sample.mp4"),
                "Directory navigation, selection and page turning do not create file-open records");
            Pump((Task)openFile.Invoke(window, new object[] { Path.Combine(fixture, "dimensions.bmp") })!);
            var recentMenu = window.FindControl<MenuItem>("RecentFilesMenu")!;
            Check(recentMenu.Items.OfType<MenuItem>().Any(item => item.Tag as string == Path.Combine(fixture, "dimensions.bmp")),
                "Explicit file opens appear in the recent-browsing menu");
            if (OperatingSystem.IsMacOS())
            {
                var nativeRecent = NativeMenu.GetMenu(window)!.Items.OfType<NativeMenuItem>().First().Menu!.Items
                    .OfType<NativeMenuItem>().Single(item => item.Header == "最近浏览记录").Menu!;
                Check(nativeRecent.Items.OfType<NativeMenuItem>().First().Header == $"1. dimensions.bmp — {fixture}",
                    "Native recent-file labels export the filename and parent path rather than the TextBlock type");
                var sourceEntry = recentMenu.Items.OfType<MenuItem>().First();
                var originalHeader = sourceEntry.Header;
                var literal = $"1. 章节(_F) 同名图片.jpg — {fixture}/含 空格目录";
                sourceEntry.Header = new TextBlock { Text = literal };
                Check(nativeRecent.Items.OfType<NativeMenuItem>().First().Header == literal,
                    "Native recent-file labels preserve Unicode, spaces and literal access-key-like filename characters");
                sourceEntry.Header = originalHeader;
            }
            var recentOpen = typeof(MainWindow).GetMethod("OpenRecentFile", BindingFlags.NonPublic | BindingFlags.Instance)!;
            Pump((Task)recentOpen.Invoke(window, new object[] { Path.Combine(fixture, "next.bmp") })!);
            Check(historyStore.Files[0] == Path.Combine(fixture, "next.bmp")
                && window.FindControl<FileGrid>("FileList")!.SelectedEntry?.Name == "next.bmp",
                "Opening a recent image uses the normal reading, selection and history flow");
            var missing = Path.Combine(fixture, "deleted.png");
            historyStore.Record(missing);
            Pump((Task)recentOpen.Invoke(window, new object[] { missing })!);
            Check(!historyStore.Files.Contains(missing) && window.FindControl<TextBlock>("StatusText")!.Text?.Contains("已移除") == true,
                "Missing recent files show a notice and remove only the unavailable record");
            var restart = new MainWindow(new RecentFilesStore(Path.Combine(fixture, "recent-files.json")), sortStore)
                { ShowInTaskbar = false, Opacity = 0, Position = new PixelPoint(-20000, -20000) };
            restart.Show();
            try
            {
                Layout(restart);
                Check(restart.FindControl<MenuItem>("SortMenu")!.Items.OfType<MenuItem>()
                    .Single(item => item.Header as string == "文件夹参与排序").IsChecked,
                    "Restart restores the folder mixing checkbox");
                Check(string.IsNullOrEmpty(restart.FindControl<BreadcrumbBar>("CurrentPath")!.Text)
                    && restart.FindControl<VirtualFolderTree>("FolderTree")!.SelectedItem is null
                    && !restart.FindControl<ScrollViewer>("ImageViewer")!.IsVisible
                    && !restart.FindControl<FileGrid>("FileList")!.IsVisible
                    && restart.FindControl<StackPanel>("WelcomePanel")!.IsVisible,
                    "A new window never restores the previous directory even with saved recent files");
                var restoredMenu = restart.FindControl<MenuItem>("RecentFilesMenu")!;
                Check(restoredMenu.Items.OfType<MenuItem>().Any(item => item.Tag as string == Path.Combine(fixture, "next.bmp")),
                    "Restart loads the recent-file menu without opening its entries");
                restoredMenu.Items.OfType<MenuItem>().Single(item => item.Header as string == "清空记录")
                    .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
                var cleared = new RecentFilesStore(Path.Combine(fixture, "recent-files.json")); cleared.Load();
                Check(cleared.Files.Count == 0 && restoredMenu.Items.OfType<MenuItem>().All(item => item.Tag is null),
                    "Clear-history menu removes persisted file paths and shows the empty state");
                if (OperatingSystem.IsMacOS())
                {
                    var nativeRecent = NativeMenu.GetMenu(restart)!.Items.OfType<NativeMenuItem>().First().Menu!.Items
                        .OfType<NativeMenuItem>().Single(item => item.Header == "最近浏览记录").Menu!;
                    var actions = nativeRecent.Items.OfType<NativeMenuItem>().Where(item => item is not NativeMenuItemSeparator).ToArray();
                    Check(actions.Select(item => item.Header)
                        .SequenceEqual(new[] { "暂无最近浏览记录", "清空记录" })
                        && actions.All(item => !item.IsEnabled),
                        "Clearing recent files updates the existing native submenu and disables empty actions");
                }
            }
            finally { restart.Close(); }
            if (OperatingSystem.IsMacOS() || OperatingSystem.IsWindows()) CheckAutomaticLocations(fixture);
            CheckAccessAndDeletedDirectories(fixture);
            CheckNavigationHistory(fixture);
            CheckReadingReturnPosition(fixture);
            CheckSearch(fixture);
        }
        finally
        {
            window.Close();
            Directory.Delete(fixture, recursive: true);
        }
        if (regressionFailures.Count > 0) throw new AggregateException("Reading regression groups failed.", regressionFailures);
        Console.WriteLine("All UI checks passed.");
    }

    private static void CheckZipReading(string fixture)
    {
        var area = Directory.CreateDirectory(Path.Combine(fixture, "ZIP 中文 路径")).FullName;
        var path = Path.Combine(area, "漫画.zip");
        using (var archive = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            foreach (var name in new[] { "chapter2/10.bmp", "chapter2/2.bmp", "chapter10/1.bmp" })
            {
                using var output = archive.CreateEntry(name).Open();
                using var input = File.OpenRead(Path.Combine(fixture, "dimensions.bmp"));
                input.CopyTo(output);
            }
            archive.CreateEntry("空目录/");
            using (var writer = new StreamWriter(archive.CreateEntry("notes.txt").Open())) writer.Write("non-image");
            using (var writer = new StreamWriter(archive.CreateEntry("nested.zip").Open())) writer.Write("nested archive placeholder");
        }
        var sources = new ContentSources(new ZipContentSource(), new LocalContentSource());
        var coverRequest = new ThumbnailService(sources).ReadAsync(new ContentItem(ContentLocation.Local(path), "漫画.zip", false, new FileInfo(path).Length), CancellationToken.None);
        Pump(coverRequest);
        using (var cover = coverRequest.GetAwaiter().GetResult())
            Check(cover is not null, "ZIP grid artwork uses the first recursively readable image as its cover");
        var history = new RecentFilesStore(Path.Combine(area, "recent.json"));
        var window = new MainWindow(history, new SortSettingsStore(Path.Combine(area, "sort.json")), accessErrors: new RecordingAccessErrors(),
            thumbnailSettings: new ThumbnailSettingsStore(Path.Combine(area, "thumb.json")))
            { ShowInTaskbar = false, Opacity = 0, Position = new PixelPoint(-20000, -20000) };
        window.Show();
        try
        {
            var open = typeof(MainWindow).GetMethod("OpenFilePath", BindingFlags.NonPublic | BindingFlags.Instance)!;
            var openDirectory = typeof(MainWindow).GetMethod("OpenDirectory", BindingFlags.NonPublic | BindingFlags.Instance,
                null, new[] { typeof(string), typeof(string) }, null)!;
            var openEntry = typeof(MainWindow).GetMethod("OpenSelectedEntry", BindingFlags.NonPublic | BindingFlags.Instance)!;
            var parent = typeof(MainWindow).GetMethod("NavigateToParent", BindingFlags.NonPublic | BindingFlags.Instance)!;
            var refresh = typeof(MainWindow).GetMethod("RefreshCurrentDirectory", BindingFlags.NonPublic | BindingFlags.Instance)!;
            var current = typeof(MainWindow).GetField("currentDirectory", BindingFlags.NonPublic | BindingFlags.Instance)!;
            var session = (ReadingSession)typeof(MainWindow).GetField("reading", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(window)!;
            var grid = window.FindControl<FileGrid>("FileList")!;
            var viewer = window.FindControl<ScrollViewer>("ImageViewer")!;
            var tree = window.FindControl<VirtualFolderTree>("FolderTree")!;
            var image = window.FindControl<Image>("PageImage")!;
            IReadOnlyList<FileEntry> Entries() => (List<FileEntry>)typeof(MainWindow)
                .GetField("currentEntries", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(window)!;
            Pump((Task)openDirectory.Invoke(window, new object?[] { area, null })!);
            grid.Select(Entries().Single(entry => entry.Name == "漫画.zip"));
            Check(window.FindControl<MenuItem>("ReadingViewMenu")!.IsEnabled, "ZIP files enable the normal reading entry point");
            Pump((Task)openEntry.Invoke(window, null)!);
            WaitUntil(() => image.Source is not null);
            Layout(window);
            WaitUntil(() => tree.SelectedItem is FolderNode root && root.Children.Any(node => node.Name == "chapter2"));
            Check(viewer.IsVisible && session.Pages.Count == 5 && session.Current!.Name == "nested.zip"
                && ((ContentLocation)current.GetValue(window)!).MemberPath == "",
                "Opening a ZIP includes root file placeholders before its naturally ordered chapter contents");
            session.Select(new ContentLocation(path, "chapter2/2.bmp"));
            typeof(MainWindow).GetMethod("ShowPage", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, null);
            Check(history.Files.SequenceEqual(new[] { path }) && !window.FindControl<TextBox>("SearchInput")!.IsEnabled,
                "Explicit ZIP opening records only its container path and disables local-filesystem search inside it");
            Check(tree.SelectedItem is FolderNode zipNode && zipNode.Location == ZipContentSource.Root(path) && zipNode.Children.Any(node => node.Name == "chapter2"),
                "ZIP roots appear and expand in the existing directory tree");
            window.FindControl<MenuItem>("NextPageMenu")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Check(session.Current!.Location.MemberPath == "chapter2/10.bmp", "ZIP page navigation reads the next natural page");
            window.FindControl<MenuItem>("NextPageMenu")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Check(session.Current!.Location.MemberPath == "chapter10/1.bmp" && !window.FindControl<MenuItem>("NextPageMenu")!.IsEnabled,
                "ZIP reading crosses chapter directories and stops at the final page");
            WaitUntil(() => (bool)typeof(MainWindow).GetProperty("CanLeaveReader", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(window)!);
            window.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
            WaitUntil(() => grid.IsVisible && ((ContentLocation?)current.GetValue(window))?.MemberPath == "chapter10"
                && tree.SelectedItem is FolderNode chapterNode && chapterNode.Location.MemberPath == "chapter10");
            Layout(window);
            Check(grid.SelectedEntry?.Location.MemberPath == "chapter10/1.bmp" && tree.SelectedItem is FolderNode selectedChapter
                && selectedChapter.Location.MemberPath == "chapter10", "Escape returns to and selects the actual ZIP chapter containing the read page");
            var props = new FilePropertyReader().ReadAsync(grid.SelectedEntry!.Item, CancellationToken.None);
            Pump(props);
            Check(props.Result.Values.ContainsKey(PropertyField.Size) && props.Result.Values[PropertyField.Type].Contains("ZIP")
                && props.Result.Values[PropertyField.PixelDimensions].Contains("2 × 3"),
                "ZIP member properties use real entry metadata without local filesystem queries");
            Pump((Task)parent.Invoke(window, null)!);
            Check(grid.IsVisible && ((ContentLocation)current.GetValue(window)!).MemberPath == ""
                && grid.SelectedEntry?.Location.MemberPath == "chapter10", "Up from a ZIP chapter selects its virtual folder in the archive root");
            var chapter = Entries().Single(entry => entry.Name == "chapter2");
            grid.Select(chapter);
            Pump((Task)openEntry.Invoke(window, null)!);
            Check(grid.IsVisible && ((ContentLocation)current.GetValue(window)!).MemberPath == "chapter2",
                "ZIP chapter folders open in the normal browsing grid");
            grid.Select(Entries().Single(entry => entry.Name == "10.bmp"));
            Pump((Task)openEntry.Invoke(window, null)!);
            Check(viewer.IsVisible && session.Pages.Count == 2 && session.Current!.Location.MemberPath == "chapter2/10.bmp",
                "Opening a ZIP chapter image scopes the reading sequence and selects that image");
            var sortMenu = window.FindControl<MenuItem>("SortMenu")!;
            sortMenu.Items.OfType<MenuItem>().Single(item => item.Header as string == "降序").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Check(session.Current!.Location.MemberPath == "chapter2/10.bmp" && session.Pages[0].Location.MemberPath == "chapter2/10.bmp",
                "Sorting archive pages preserves the selected member and reorders the scoped reading sequence");
            Pump((Task)refresh.Invoke(window, null)!);
            Check(viewer.IsVisible && session.Current!.Location.MemberPath == "chapter2/10.bmp", "ZIP refresh preserves the current reading member");
            WaitUntil(() => (bool)typeof(MainWindow).GetProperty("CanLeaveReader", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(window)!);
            window.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Back });
            WaitUntil(() => grid.IsVisible && ((ContentLocation)current.GetValue(window)!).MemberPath == "");
            Check(grid.SelectedEntry?.Location.MemberPath == "chapter2",
                "Backspace leaves ZIP chapter reading for its virtual parent and selects the departed directory");
            grid.Select(Entries().Single(entry => entry.Name == "nested.zip"));
            Pump((Task)openEntry.Invoke(window, null)!);
            WaitUntil(() => FilePlaceholderPages.FileName((Bitmap?)typeof(MainWindow)
                .GetField("bitmap", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(window)) == "nested.zip");
            Check(viewer.IsVisible && session.Current!.Location.MemberPath == "nested.zip",
                "Nested ZIP members open a file placeholder without reading their inner contents or launching a system application");
            WaitUntil(() => (bool)typeof(MainWindow).GetProperty("CanLeaveReader", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(window)!);
            window.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Back });
            WaitUntil(() => grid.IsVisible && ((ContentLocation)current.GetValue(window)!).IsLocal);
            Check(((ContentLocation)current.GetValue(window)!).IsLocal && grid.SelectedEntry?.Location == ContentLocation.Local(path),
                "Backspace from a ZIP root returns to the physical folder and selects the archive file");
            Pump((Task)open.Invoke(window, new object[] { path })!);
            Check(session.Index == 0, "Reopening a ZIP starts at its first page without silently resuming progress");
            var empty = Path.Combine(area, "empty.zip");
            using (ZipFile.Open(empty, ZipArchiveMode.Create)) { }
            Pump((Task)open.Invoke(window, new object[] { empty })!);
            Check(grid.IsVisible && session.Pages.Count == 0 && window.FindControl<TextBlock>("StatusText")!.Text == "空压缩包",
                "An empty ZIP remains browsable with an explicit no-content result");
            var broken = Path.Combine(area, "broken.zip");
            File.WriteAllText(broken, "invalid archive");
            Pump((Task)open.Invoke(window, new object[] { broken })!);
            WaitUntil(() => FilePlaceholderPages.FileName(image.Source as Bitmap) == "broken.zip");
            Check(((ContentLocation)current.GetValue(window)!).FilePath == empty
                && typeof(MainWindow).GetField("lastDirectoryError", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window) is InvalidDataException,
                "A corrupt ZIP displays its type icon and preserves the previous browsing location");
            Pump((Task)open.Invoke(window, new object[] { path })!);
            Pump((Task)typeof(MainWindow).GetMethod("ReturnFromReading", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, null)!);
            WaitUntil(() =>
            {
                try { File.Delete(path); return true; }
                catch (IOException) { return false; }
            });
            Pump((Task)refresh.Invoke(window, null)!);
            Check(((ContentLocation)current.GetValue(window)!).IsLocal && ((ContentLocation)current.GetValue(window)!).FilePath == area,
                "Refreshing a removed ZIP recovers to its real containing folder");
        }
        finally { window.Close(); }
        Check(!Directory.Exists(Path.Combine(area, "chapter2")), "ZIP reading never extracts member directories to disk");
    }

    private static void CheckDamagedArchive(string fixture)
    {
        var area = Directory.CreateDirectory(Path.Combine(fixture, "damaged-archive")).FullName;
        var path = Path.Combine(area, "mixed.zip");
        using (var archive = ZipFile.Open(path, ZipArchiveMode.Create))
            foreach (var name in new[] { "1.bmp", "2.bmp", "3.bmp" })
            {
                using var output = archive.CreateEntry(name, CompressionLevel.NoCompression).Open();
                using var input = File.OpenRead(Path.Combine(fixture, "dimensions.bmp"));
                input.CopyTo(output);
            }
        var bytes = File.ReadAllBytes(path);
        var headers = Enumerable.Range(0, bytes.Length - 3).Where(i => BitConverter.ToUInt32(bytes, i) == 0x04034b50).ToArray();
        bytes[headers[1] + 30 + BitConverter.ToUInt16(bytes, headers[1] + 26) + BitConverter.ToUInt16(bytes, headers[1] + 28)] ^= 1;
        File.WriteAllBytes(path, bytes);
        var sources = new ContentSources(new ZipContentSource(), new LocalContentSource());
        var thumbs = new ThumbnailService(sources);
        var item = new ContentItem(ContentLocation.Local(path), "mixed.zip", false, bytes.Length);
        using var entry = new FileEntry(item);
        using var loader = new VisibleThumbnailLoader(thumbs);
        loader.SetVisible(new[] { entry });
        WaitUntil(() => entry.HasThumbnail);
        Check(!entry.IsArchiveDamaged, "A readable cover does not claim full archive verification");
        var errors = new RecordingAccessErrors();
        var window = new MainWindow(new RecentFilesStore(Path.Combine(area, "recent.json")),
            accessErrors: errors, thumbnailSettings: new ThumbnailSettingsStore(Path.Combine(area, "thumb.json")))
            { ShowInTaskbar = false, Opacity = 0, Position = new PixelPoint(-20000, -20000) };
        window.Show();
        try
        {
            var open = typeof(MainWindow).GetMethod("OpenFilePath", BindingFlags.NonPublic | BindingFlags.Instance)!;
            var image = window.FindControl<Image>("PageImage")!;
            var session = (ReadingSession)typeof(MainWindow).GetField("reading", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(window)!;
            Pump((Task)open.Invoke(window, new object[] { path })!);
            WaitUntil(() => image.Source is not null);
            Check(session.Pages.Count == 3, "Partly corrupt archives open on a healthy first page with all page positions retained");
            window.FindControl<MenuItem>("NextPageMenu")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            WaitUntil(() => FilePlaceholderPages.IsPlaceholder(image.Source as Bitmap) && entry.IsArchiveDamaged);
            Check(image.Source is Bitmap placeholder && FilePlaceholderPages.FileName(placeholder) == "2.bmp" && session.Index == 1,
                "CRC failure displays the native file icon at the original page position");
            Check(!entry.HasThumbnail && ArchiveHealth.DamagedMember(path) == "2.bmp",
                "Damage immediately removes an already displayed cover and identifies the bad member");
            var panel = window.FindControl<FilePropertiesPanel>("PropertiesPanel")!;
            WaitUntil(() => panel.FindControl<TextBlock>("PropertyHint")!.Text == "当前压缩包已损坏");
            Check(panel.FindControl<TextBlock>("PropertyHint")!.Text == "当前压缩包已损坏" && errors.Locations.Count == 0,
                "Properties show the concise damaged-archive notice without a per-page modal dialog");
            Layout(window);
            using (var screenshot = new RenderTargetBitmap(new PixelSize((int)window.ClientSize.Width, (int)window.ClientSize.Height)))
            { screenshot.Render((Control)window.Content!); screenshot.Save(Path.Combine(Path.GetTempPath(), "LazyCat-damaged-page-preview.png")); }
            var cover = thumbs.ReadAsync(item, CancellationToken.None); Pump(cover);
            Check(cover.Result is null, "A known damaged archive never republishes a healthy cover");
            window.FindControl<MenuItem>("NextPageMenu")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            WaitUntil(() => image.Source is Bitmap good && good.PixelSize.Width == 2);
            Check(session.Index == 2 && entry.IsArchiveDamaged,
                "Next page reads normally while the container retains its damage badge");
            var memberThumb = thumbs.ReadAsync(new ContentItem(new(path, "3.bmp"), "3.bmp", false, null), CancellationToken.None);
            Pump(memberThumb); using var goodThumb = memberThumb.Result;
            Check(goodThumb is not null, "Damage suppresses archive covers without hiding healthy member thumbnails");
            Check(File.ReadAllBytes(path).SequenceEqual(bytes), "Placeholder and health tracking never modify source archive bytes");
            var broken = Path.Combine(area, "broken.zip"); File.WriteAllText(broken, "invalid ZIP");
            Pump((Task)open.Invoke(window, new object[] { broken })!);
            WaitUntil(() => FilePlaceholderPages.FileName(image.Source as Bitmap) == "broken.zip");
            Check(errors.Locations.Count == 0 && session.Current!.Location.FilePath == broken,
                "Opening an unreadable archive displays its type icon");
            var invalidImage = Path.Combine(area, "invalid-image.zip");
            using (var zip = ZipFile.Open(invalidImage, ZipArchiveMode.Create))
            using (var writer = new StreamWriter(zip.CreateEntry("page.jpg").Open())) writer.Write("not an image, but valid ZIP CRC");
            Pump((Task)open.Invoke(window, new object[] { invalidImage })!);
            WaitUntil(() => FilePlaceholderPages.IsPlaceholder(image.Source as Bitmap));
            Check(ArchiveHealth.DamagedMember(invalidImage) is null && errors.Locations.Count == 0,
                "An unrecognized image with valid ZIP CRC uses its file icon without falsely marking archive damage");
            var unchangedTime = File.GetLastWriteTimeUtc(path);
            File.SetLastWriteTimeUtc(path, unchangedTime.AddSeconds(5));
            entry.RefreshArchiveHealth();
            Check(!entry.IsArchiveDamaged, "A changed physical archive invalidates the observed damage status");
        }
        finally { window.Close(); }
    }

    private static void CheckArchiveAdjacentNavigation(string fixture)
    {
        var area = Directory.CreateDirectory(Path.Combine(fixture, "mixed-reading-directories")).FullName;
        var first = Directory.CreateDirectory(Path.Combine(area, "chapter1")).FullName;
        var fourth = Directory.CreateDirectory(Path.Combine(area, "chapter20")).FullName;
        var last = Directory.CreateDirectory(Path.Combine(area, "chapter50")).FullName;
        foreach (var directory in new[] { first, fourth, last })
            File.Copy(Path.Combine(fixture, "dimensions.bmp"), Path.Combine(directory, "page.bmp"));
        var zip = Path.Combine(area, "chapter2.zip");
        var cbz = Path.Combine(area, "chapter10.cbz");
        var empty = Path.Combine(area, "chapter30.zip");
        var broken = Path.Combine(area, "chapter40.zip");
        void WriteZip(string path, params string[] names)
        {
            using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
            foreach (var name in names)
            {
                using var output = archive.CreateEntry(name).Open();
                using var input = File.OpenRead(Path.Combine(fixture, "dimensions.bmp"));
                input.CopyTo(output);
            }
        }
        WriteZip(zip, "chapter1/page.bmp", "chapter2/page.bmp", "chapter10/page.bmp", "chapter5.zip");
        WriteZip(cbz, "page.bmp");
        WriteZip(empty);
        File.WriteAllText(broken, "invalid ZIP");
        File.WriteAllText(Path.Combine(area, "chapter3.gz"), "unsupported archive");
        var history = new RecentFilesStore(Path.Combine(area, "recent.json"));
        var window = new MainWindow(history, new SortSettingsStore(Path.Combine(area, "sort.json")), accessErrors: new RecordingAccessErrors(),
            thumbnailSettings: new ThumbnailSettingsStore(Path.Combine(area, "thumb.json")))
            { ShowInTaskbar = false, Opacity = 0, Position = new PixelPoint(-20000, -20000) };
        window.Show();
        try
        {
            var open = typeof(MainWindow).GetMethod("OpenFilePath", BindingFlags.NonPublic | BindingFlags.Instance)!;
            var adjacent = typeof(MainWindow).GetMethod("NavigateAdjacentFolder", BindingFlags.NonPublic | BindingFlags.Instance)!;
            var refresh = typeof(MainWindow).GetMethod("RefreshAdjacentFoldersAsync", BindingFlags.NonPublic | BindingFlags.Instance)!;
            var selected = typeof(MainWindow).GetMethod("OpenSelectedEntry", BindingFlags.NonPublic | BindingFlags.Instance)!;
            var current = typeof(MainWindow).GetField("currentDirectory", BindingFlags.NonPublic | BindingFlags.Instance)!;
            var busy = typeof(MainWindow).GetField("navigatingAdjacent", BindingFlags.NonPublic | BindingFlags.Instance)!;
            var session = (ReadingSession)typeof(MainWindow).GetField("reading", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(window)!;
            var grid = window.FindControl<FileGrid>("FileList")!;
            var viewer = window.FindControl<ScrollViewer>("ImageViewer")!;
            var image = window.FindControl<Image>("PageImage")!;
            var previous = window.FindControl<MenuItem>("PreviousFolderMenu")!;
            var next = window.FindControl<MenuItem>("NextFolderMenu")!;
            string? AdjacentTarget(bool forward) => (typeof(MainWindow).GetField(forward ? "nextFolder" : "previousFolder",
                BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(window) as ContentLocation)?.DisplayPath;
            ContentLocation Location() => (ContentLocation)current.GetValue(window)!;
            void Refresh() => Pump((Task)refresh.Invoke(window, null)!);
            void Go(int direction)
            {
                WaitUntil(() => (bool)typeof(MainWindow).GetProperty("CanLeaveReader", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(window)!);
                Pump((Task)adjacent.Invoke(window, new object[] { direction })!);
            }
            void Open(string path) => Pump((Task)open.Invoke(window, new object[] { path })!);
            void Sort(string label) => window.FindControl<MenuItem>("SortMenu")!.Items.OfType<MenuItem>()
                .Single(item => item.Header as string == label).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Open(Path.Combine(first, "page.bmp"));
            window.FindControl<MenuItem>("ActualSizeMenu")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Refresh();
            Check(!previous.IsEnabled && next.IsEnabled && AdjacentTarget(true) == ZipContentSource.Root(zip).DisplayPath,
                "Ordinary folders and ZIP roots share one naturally ordered adjacent-directory list");
            next.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            WaitUntil(() => Location() == ZipContentSource.Root(zip) && viewer.IsVisible && !(bool)busy.GetValue(window)!);
            WaitUntil(() => image.Source is not null && !window.FindControl<Border>("ReadingLoadingIndicator")!.IsVisible);
            Check(session.Index == 0 && session.Pages.Count == 4 && image.Stretch == Stretch.Uniform,
                "Adjacent menu enters a ZIP as a reading directory and resets temporary original zoom");
            Refresh();
            Check(AdjacentTarget(false) == first && AdjacentTarget(true) == ZipContentSource.Root(cbz).DisplayPath,
                "A ZIP root finds its ordinary-folder predecessor and CBZ successor rather than being disabled");
            Go(1);
            Check(Location() == ZipContentSource.Root(cbz) && viewer.IsVisible && session.Index == 0,
                "Next adjacent directory crosses from ZIP to CBZ without an unsupported-file dialog");
            Go(1);
            Check(Location() == ContentLocation.Local(fourth) && viewer.IsVisible && image.Stretch == Stretch.Uniform,
                "Archive reading can continue into an ordinary sibling folder");
            Go(1);
            Check(Location() == ZipContentSource.Root(empty) && grid.IsVisible && session.Pages.Count == 0,
                "An empty adjacent ZIP opens as an empty directory without being skipped");
            Go(1);
            Check(Location() == ZipContentSource.Root(empty) && grid.IsVisible
                && typeof(MainWindow).GetField("lastDirectoryError", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(window) is Exception,
                "A damaged adjacent ZIP preserves the current directory and reports the failure");
            Check(history.Files.SequenceEqual(new[] { Path.Combine(first, "page.bmp") }),
                "Navigating through ZIP directories does not add implicit file-open records");
            File.Delete(broken);
            Go(1);
            Refresh();
            Check(Location() == ContentLocation.Local(last) && grid.IsVisible && !next.IsEnabled,
                "Adjacent execution rechecks deleted archives and preserves preview mode at the last directory");
            Pump((Task)typeof(MainWindow).GetMethod("OpenDirectory", BindingFlags.NonPublic | BindingFlags.Instance,
                [typeof(string), typeof(string)])!.Invoke(window, new object?[] { area, null })!);
            Sort("降序");
            Pump((Task)typeof(MainWindow).GetMethod("OpenDirectory", BindingFlags.NonPublic | BindingFlags.Instance,
                [typeof(string), typeof(string)])!.Invoke(window, new object?[] { last, null })!);
            Refresh();
            Check(!previous.IsEnabled && AdjacentTarget(true) == ZipContentSource.Root(empty).DisplayPath,
                "Descending order treats archive roots and folders as peers");
            Go(1);
            Check(Location() == ZipContentSource.Root(empty) && grid.IsVisible,
                "Preview navigation into an archive stays in its virtual directory grid");
            Pump((Task)typeof(MainWindow).GetMethod("OpenDirectory", BindingFlags.NonPublic | BindingFlags.Instance,
                [typeof(string), typeof(string)])!.Invoke(window, new object?[] { area, null })!);
            Sort("升序"); Open(zip);
            session.Select(new ContentLocation(zip, "chapter1/page.bmp"));
            typeof(MainWindow).GetMethod("ShowPage", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, null);
            window.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
            WaitUntil(() => Location().MemberPath == "chapter1" && grid.IsVisible);
            var entries = (List<FileEntry>)typeof(MainWindow).GetField("currentEntries", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(window)!;
            grid.Select(entries.Single(entry => entry.Name == "page.bmp"));
            Pump((Task)selected.Invoke(window, null)!);
            window.FindControl<MenuItem>("ActualSizeMenu")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Refresh();
            Check(!previous.IsEnabled && AdjacentTarget(true) == new ContentLocation(zip, "chapter2").DisplayPath,
                "Archive chapter siblings use their virtual parent and omit nested archive files");
            Go(1);
            // Directory navigation returns before the image's asynchronous display commit.
            if (viewer.IsVisible) WaitUntil(() => !window.FindControl<Border>("ReadingLoadingIndicator")!.IsVisible);
            Console.WriteLine($"ADJACENT chapter: location={Location().DisplayPath}; viewer={viewer.IsVisible}; count={session.Pages.Count}; page={session.Current?.Location.MemberPath}; stretch={image.Stretch}; loading={window.FindControl<Border>("ReadingLoadingIndicator")!.IsVisible}");
            Check(Location() == new ContentLocation(zip, "chapter2") && viewer.IsVisible && session.Pages.Count == 1
                && session.Current!.Location.MemberPath == "chapter2/page.bmp" && image.Stretch == Stretch.Uniform,
                "Adjacent navigation distinguishes chapter paths within the same archive and scopes reading correctly");
            Go(1);
            Refresh();
            Check(Location() == new ContentLocation(zip, "chapter10") && previous.IsEnabled && !next.IsEnabled,
                "Archive chapter natural ordering reaches its own last sibling without crossing archive boundaries");
            Go(-1);
            Check(Location().MemberPath == "chapter2" && viewer.IsVisible, "Previous adjacent chapter returns to the actual preceding archive directory");
            Sort("降序"); Refresh();
            Check(AdjacentTarget(false) == new ContentLocation(zip, "chapter1").DisplayPath
                && AdjacentTarget(true) == new ContentLocation(zip, "chapter10").DisplayPath,
                "Sorting a chapter preserves the virtual parent's independent sibling order");
            window.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
            Layout(window);
            Go(-1);
            Check(Location().MemberPath == "chapter1" && grid.IsVisible,
                "Archive chapter adjacency also preserves browsing mode");
            Sort("升序");
            Open(zip);
            window.FindControl<MenuItem>("NextPageMenu")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            var savedPage = session.Current!.Location;
            Go(1);
            var back = typeof(MainWindow).GetMethod("NavigateHistory", BindingFlags.NonPublic | BindingFlags.Instance)!;
            Pump((Task)back.Invoke(window, new object[] { -1 })!);
            Check(Location() == ZipContentSource.Root(zip) && viewer.IsVisible && session.Current!.Location == savedPage,
                "History restores the exact archive page after an adjacent archive transition");
            Go(-1);
            Check(Location() == ContentLocation.Local(first) && viewer.IsVisible && session.Index == 0,
                "Previous from an archive root returns to its ordinary sibling folder in reading mode");
            // Hold an unchanged writer so protection is unavailable and external-change recovery remains testable.
            using var externalArchiveWriter = new FileStream(zip, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete);
            Open(zip);
            session.Select(new ContentLocation(zip, "chapter1/page.bmp"));
            typeof(MainWindow).GetMethod("ShowPage", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, null);
            window.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
            WaitUntil(() => Location().MemberPath == "chapter1" && grid.IsVisible);
            entries = (List<FileEntry>)typeof(MainWindow).GetField("currentEntries", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(window)!;
            grid.Select(entries.Single(entry => entry.Name == "page.bmp"));
            Pump((Task)selected.Invoke(window, null)!);
            WaitUntil(() => image.Source is not null);
            var visiblePage = image.Source;
            externalArchiveWriter.SetLength(0);
            externalArchiveWriter.Write(System.Text.Encoding.UTF8.GetBytes("corrupted while browsing its chapter"));
            externalArchiveWriter.Flush();
            Refresh();
            Go(1);
            Check(Location().MemberPath == "chapter1" && viewer.IsVisible && ReferenceEquals(image.Source, visiblePage)
                && !previous.IsEnabled && !next.IsEnabled && !string.IsNullOrWhiteSpace(window.FindControl<TextBlock>("StatusText")!.Text)
                && !window.FindControl<TextBlock>("StatusText")!.Text!.StartsWith("无法读取相邻阅读目录", StringComparison.Ordinal),
                "A corrupt virtual parent disables stale targets and preserves the displayed page without crashing");
        }
        finally { window.Close(); }
    }

    private static void CheckPlayback(string fixture)
    {
        var area = Directory.CreateDirectory(Path.Combine(fixture, "playback")).FullName;
        for (var i = 0; i < 5; i++)
        {
            using var pixels = new SkiaSharp.SKBitmap(80, 120);
            pixels.Erase(SkiaSharp.SKColors.CornflowerBlue);
            using var data = pixels.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
            using var file = File.Create(Path.Combine(area, $"{i}.png")); data.SaveTo(file);
        }
        var settingsPath = Path.Combine(area, "playback.json");
        var settings = new PlaybackSettingsStore(settingsPath);
        Check(settings.Load() == 3, "Playback defaults to three seconds with no saved settings");
        File.WriteAllText(settingsPath, "2"); Check(settings.Load() == 3, "Unsupported saved speeds fall back to three seconds");
        File.WriteAllText(settingsPath, "broken"); Check(settings.Load() == 3, "Corrupt playback settings do not prevent startup");
        var window = new MainWindow(new RecentFilesStore(Path.Combine(area, "recent.json")), playbackSettings: settings,
            thumbnailSettings: new ThumbnailSettingsStore(Path.Combine(area, "thumb.json")))
            { ShowInTaskbar = false, Opacity = 0, Position = new PixelPoint(-20000, -20000) };
        window.Show();
        var flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var session = (ReadingSession)typeof(MainWindow).GetField("reading", flags)!.GetValue(window)!;
        var playing = typeof(MainWindow).GetField("autoPlaying", flags)!;
        var due = typeof(MainWindow).GetField("playbackReadyAt", flags)!;
        var tick = typeof(MainWindow).GetMethod("PlaybackTick", flags)!;
        bool Playing() => (bool)playing.GetValue(window)!;
        bool Ready() => !window.FindControl<Border>("ReadingLoadingIndicator")!.IsVisible
            && !window.FindControl<PageTurnOverlay>("PageTurnEffect")!.IsVisible && window.FindControl<Image>("PageImage")!.Source is not null;
        void Click(string name) => window.FindControl<MenuItem>(name)!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        ContextMenu ReadingMenu(MainWindow owner)
        {
            var target = typeof(MainWindow).GetMethod("CurrentOperationTarget", flags)!.Invoke(owner, null);
            typeof(MainWindow).GetMethod("ShowFileContextMenu", flags)!.Invoke(owner, [owner.FindControl<Grid>("ReaderArea"), target]);
            return (ContextMenu)typeof(MainWindow).GetField("activeContextMenu", flags)!.GetValue(owner)!;
        }
        static MenuItem[] MenuItems(ContextMenu menu) => menu.ItemsSource!.OfType<MenuItem>().ToArray();
        void TogglePlayback(MainWindow owner)
        {
            var menu = ReadingMenu(owner);
            MenuItems(menu).Single(item => item.Header is "自动播放" or "暂停自动播放")
                .RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            menu.Close();
        }
        void Open(string path)
        { Pump((Task)typeof(MainWindow).GetMethod("OpenFilePath", flags)!.Invoke(window, new object[] { path })!); WaitUntil(Ready); Layout(window); }
        void AdvanceNow()
        { due.SetValue(window, Stopwatch.GetTimestamp() - Stopwatch.Frequency * 10); tick.Invoke(window, new object?[] { null, EventArgs.Empty }); }
        try
        {
            Check(!window.FindControl<Button>("AutoPlayButton")!.IsEnabled, "Playback cannot start outside reading");
            Open(Path.Combine(area, "0.png"));
            var pictureMenu = ReadingMenu(window);
            var speedItems = MenuItems(pictureMenu).Single(item => item.Header is "播放速度").Items.OfType<MenuItem>().ToArray();
            Check(!Playing() && speedItems.Single(item => item.Header is "3 秒").IsChecked
                && ToolTip.GetTip(window.FindControl<Button>("AutoPlayButton")!) is null,
                "The image menu marks the default speed while playback starts stopped");
            pictureMenu.Close();
            TogglePlayback(window); Pump(Task.Delay(180));
            pictureMenu = ReadingMenu(window);
            Check(Playing() && session.Index == 0 && MenuItems(pictureMenu).Any(item => item.Header is "暂停自动播放"),
                "Starting playback does not immediately turn the page and offers Pause in the image menu");
            MenuItems(pictureMenu).Single(item => item.Header is "播放速度").Items.OfType<MenuItem>().Single(item => item.Header is "1 秒")
                .RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            pictureMenu.Close();
            pictureMenu = ReadingMenu(window);
            Check(Playing() && settings.Load() == 1 && MenuItems(pictureMenu).Single(item => item.Header is "播放速度")
                .Items.OfType<MenuItem>().Single(item => item.Header is "1 秒").IsChecked,
                "Changing speed preserves playback and persists the selected one-second interval");
            pictureMenu.Close();
            // Native dispatcher timers require an event loop, not just RunJobs.
            using (var run = new CancellationTokenSource(1600)) Dispatcher.UIThread.MainLoop(run.Token);
            WaitUntil(() => session.Index == 1, 4000); WaitUntil(Ready);
            Check(Playing() && session.Index == 1, "The real timer advances one page after a full one-second reading interval");
            window.FindControl<Grid>("ReaderArea")!.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
            var list = window.FindControl<FileGrid>("FileList")!;
            Check(!Playing() && list.IsVisible && list.SelectedEntry?.Name == "1.png",
                "Escape stops ordinary image playback and returns to the current image in its folder");
            Open(Path.Combine(area, "1.png"));
            var playButton = window.FindControl<Button>("AutoPlayButton")!;
            playButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(Playing(), "The footer play button shares the menu playback command");
            var beginPress = typeof(MainWindow).GetMethod("BeginReadingPointer", flags)!;
            Check((bool)beginPress.Invoke(window, [new Point(30, 30), MouseButton.Right, true])!,
                "The reader accepts a right-button hold during playback");
            AdvanceNow();
            Check(Playing() && session.Index == 1 && due.GetValue(window) is null,
                "Playback waits for the right-button hold instead of advancing behind it");
            typeof(MainWindow).GetMethod("CancelReadingPan", flags)!.Invoke(window, null);
            var menu = new ContextMenu { ItemsSource = new[] { new MenuItem { Header = "播放菜单测试" } } };
            typeof(MainWindow).GetField("activeContextMenu", flags)!.SetValue(window, menu);
            menu.Open(playButton); Dispatcher.UIThread.RunJobs();
            AdvanceNow();
            Check(Playing() && session.Index == 1 && due.GetValue(window) is null,
                "An open menu suspends the countdown without silently advancing behind it");
            menu.Close(); tick.Invoke(window, new object?[] { null, EventArgs.Empty });
            Check(Playing() && session.Index == 1 && due.GetValue(window) is long,
                "Closing the menu starts a fresh full reading interval");
            if (OperatingSystem.IsMacOS())
            {
                var view = NativeMenu.GetMenu(window)!.Items.OfType<NativeMenuItem>().Single(item => item.Header == "查看").Menu!;
                Check(view.Items.OfType<NativeMenuItem>().Any(item => item.Header == "书签管理")
                    && view.Items.OfType<NativeMenuItem>().All(item => item.Header is not ("自动播放" or "播放速度")),
                    "The Mac View menu offers bookmark management at the former playback location");
                var sort = view.Items.OfType<NativeMenuItem>().Single(item => item.Header == "排序方式").Menu!;
                var nativeEvents = typeof(NativeMenu).GetInterfaces().Single(type => type.Name == "INativeMenuExporterEventsImplBridge");
                void NativeEvent(NativeMenu native, string name) => nativeEvents.GetMethod(name)!.Invoke(native, null);
                NativeEvent(view, "RaiseOpening");
                AdvanceNow();
                Check(Playing() && session.Index == 1 && due.GetValue(window) is null,
                    "Mac native top menu suspends playback without advancing behind the menu bar");
                NativeEvent(sort, "RaiseOpening");
                NativeEvent(view, "RaiseClosed");
                AdvanceNow();
                Check(Playing() && session.Index == 1 && due.GetValue(window) is null,
                    "A native submenu retains the playback guard until its own close event");
                NativeEvent(sort, "RaiseClosed");
                tick.Invoke(window, new object?[] { null, EventArgs.Empty });
                Check(Playing() && session.Index == 1 && due.GetValue(window) is long,
                    "Closing all native menus starts a fresh full reading interval");
                due.SetValue(window, Stopwatch.GetTimestamp() - Stopwatch.Frequency * 10);
                NativeEvent(view, "RaiseOpening");
                NativeEvent(view, "RaiseClosed");
                tick.Invoke(window, new object?[] { null, EventArgs.Empty });
                Check(Playing() && session.Index == 1 && due.GetValue(window) is long,
                    "A native menu opened and closed between timer ticks still resets the full reading interval");
            }
            playButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(!Playing(), "The footer pause button stops playback");
            var footer = window.FindControl<Border>("ReadingFooter")!;
            using (var screenshot = new RenderTargetBitmap(new PixelSize((int)Math.Ceiling(footer.Bounds.Width), (int)Math.Ceiling(footer.Bounds.Height))))
            { screenshot.Render(footer); screenshot.Save(Path.Combine(Path.GetTempPath(), "LazyCat-playback-footer.png")); }
            TogglePlayback(window); Click("FlipHorizontalMenu"); WaitUntil(Ready);
            Check(!Playing(), "A manual image transformation pauses playback");
            TogglePlayback(window); Click("NextPageMenu"); WaitUntil(Ready);
            Check(!Playing() && session.Index == 2, "A manual page turn pauses playback and advances only once");
            TogglePlayback(window); window.WindowState = WindowState.Minimized;
            Check(!Playing(), "Minimizing the window pauses playback"); window.WindowState = WindowState.Normal;
            TogglePlayback(window); AdvanceNow(); WaitUntil(Ready);
            AdvanceNow(); WaitUntil(Ready);
            Check(session.Index == 4 && !Playing() && !window.FindControl<Button>("AutoPlayButton")!.IsEnabled,
                "Playback stops on the final page without wrapping or changing directories");
            window.FindControl<Button>("FirstPageButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); WaitUntil(Ready); Click("PageLayoutMenu"); WaitUntil(Ready);
            Click("ReadingDirectionMenu"); WaitUntil(Ready); TogglePlayback(window); AdvanceNow(); WaitUntil(Ready);
            Check(Playing() && session.Index == 1 && session.SpreadEnd == 2,
                "Leftward double-page playback follows the isolated jump page with a complete portrait pair");
            AdvanceNow(); WaitUntil(Ready);
            Check(session.Index == 3 && session.SpreadEnd == 4 && !Playing(), "Double-page playback stops normally on the final group after the jump anchor");
            window.FindControl<Button>("FirstPageButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); WaitUntil(Ready); TogglePlayback(window); Click("FolderViewMenu");
            Check(!Playing(), "Returning to the directory stops playback");
            var pdf = SchedulingPdf(area, 3);
            Open(pdf);
            var pdfMenu = ReadingMenu(window);
            Check(!window.FindControl<Button>("AutoPlayButton")!.IsVisible
                && MenuItems(pdfMenu).All(item => item.Header is not ("自动播放" or "播放速度")),
                "PDF reading offers neither playback control nor playback speed");
            pdfMenu.Close();
            settings.Save(5); Check(settings.Load() == 5, "Five-second speed persists independently of playback state");
            settings.Save(3);
        }
        finally { window.Close(); }

        var decoder = new ControlledSpreadDecoder();
        var slow = new MainWindow(new RecentFilesStore(Path.Combine(area, "slow-recent.json")), pageDecoder: decoder,
            playbackSettings: settings, thumbnailSettings: new ThumbnailSettingsStore(Path.Combine(area, "slow-thumb.json")))
            { ShowInTaskbar = false, Opacity = 0, Position = new PixelPoint(-20000, -20000) };
        slow.Show();
        try
        {
            var slowSession = (ReadingSession)typeof(MainWindow).GetField("reading", flags)!.GetValue(slow)!;
            Pump((Task)typeof(MainWindow).GetMethod("OpenFilePath", flags)!.Invoke(slow, new object[] { Path.Combine(area, "0.png") })!);
            WaitUntil(() => decoder.Requests.Count >= 1);
            Check(!slow.FindControl<Button>("AutoPlayButton")!.IsEnabled, "Loading a first page cannot start playback");
            decoder.Requests[0].Completion.SetResult(new Bitmap(Path.Combine(area, "0.png")));
            WaitUntil(() => !slow.FindControl<Border>("ReadingLoadingIndicator")!.IsVisible); Layout(slow);
            TogglePlayback(slow); due.SetValue(slow, Stopwatch.GetTimestamp() - Stopwatch.Frequency * 10);
            tick.Invoke(slow, new object?[] { null, EventArgs.Empty });
            WaitUntil(() => decoder.Requests.Count >= 2);
            Pump(Task.Delay(1100));
            Check((bool)playing.GetValue(slow)! && slowSession.Index == 1 && due.GetValue(slow) is null,
                "An incomplete page never starts its reading countdown or queues another turn");
            decoder.Requests[1].Completion.SetResult(new Bitmap(Path.Combine(area, "1.png")));
            WaitUntil(() => !slow.FindControl<Border>("ReadingLoadingIndicator")!.IsVisible && !slow.FindControl<PageTurnOverlay>("PageTurnEffect")!.IsVisible);
            Check(due.GetValue(slow) is long && slowSession.Index == 1, "A newly displayed page starts a fresh reading interval after loading and animation");
            due.SetValue(slow, Stopwatch.GetTimestamp() - Stopwatch.Frequency * 10); tick.Invoke(slow, new object?[] { null, EventArgs.Empty });
            WaitUntil(() => decoder.Requests.Count >= 3);
            decoder.Requests[2].Completion.SetException(new InvalidDataException("playback test unreadable page"));
            WaitUntil(() => !(bool)playing.GetValue(slow)!);
            Check(slowSession.Index == 2 && !slow.FindControl<Button>("AutoPlayButton")!.IsEnabled,
                "A decoding failure stops playback on the failed page without silently skipping it");
        }
        finally { slow.Close(); }
        Check(!(bool)playing.GetValue(slow)!, "Closing the window stops and releases the playback timer");
    }

    private static void CheckReadingRotation(string fixture)
    {
        var area = Directory.CreateDirectory(Path.Combine(fixture, "reading-rotation")).FullName;
        var path = Path.Combine(area, "0.png");
        using (var pixels = new SkiaSharp.SKBitmap(120, 240))
        using (var canvas = new SkiaSharp.SKCanvas(pixels))
        using (var paint = new SkiaSharp.SKPaint())
        {
            paint.Color = SkiaSharp.SKColors.Red; canvas.DrawRect(0, 0, 60, 120, paint);
            paint.Color = SkiaSharp.SKColors.Blue; canvas.DrawRect(60, 0, 60, 120, paint);
            paint.Color = SkiaSharp.SKColors.Green; canvas.DrawRect(0, 120, 60, 120, paint);
            paint.Color = SkiaSharp.SKColors.Yellow; canvas.DrawRect(60, 120, 60, 120, paint);
            using var image = SkiaSharp.SKImage.FromBitmap(pixels);
            using var data = image.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
            using var output = File.Create(path); data.SaveTo(output);
        }
        var original = File.ReadAllBytes(path);
        File.Copy(path, Path.Combine(area, "1.png"));
        File.Copy(path, Path.Combine(area, "2.png"));
        var archive = Path.Combine(fixture, "rotation.zip");
        using (var zip = ZipFile.Open(archive, ZipArchiveMode.Create))
        { zip.CreateEntryFromFile(path, "0.png"); zip.CreateEntryFromFile(path, "1.png"); }
        var archiveBytes = File.ReadAllBytes(archive);
        var window = new MainWindow(new RecentFilesStore(Path.Combine(area, "recent.json")),
            thumbnailSettings: new ThumbnailSettingsStore(Path.Combine(area, "thumb.json")))
            { ShowInTaskbar = false, Opacity = 0, Position = new PixelPoint(-20000, -20000) };
        window.Show();
        try
        {
            var open = typeof(MainWindow).GetMethod("OpenFilePath", BindingFlags.NonPublic | BindingFlags.Instance)!;
            var rotation = typeof(MainWindow).GetField("displayedRotation", BindingFlags.NonPublic | BindingFlags.Instance)!;
            var image = window.FindControl<Image>("PageImage")!;
            var viewer = window.FindControl<ScrollViewer>("ImageViewer")!;
            var right = window.FindControl<MenuItem>("RotateRightMenu")!;
            var horizontal = window.FindControl<MenuItem>("FlipHorizontalMenu")!;
            var vertical = window.FindControl<MenuItem>("FlipVerticalMenu")!;
            var reset = window.FindControl<MenuItem>("ResetRotationMenu")!;
            void Click(string name) => window.FindControl<MenuItem>(name)!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            void Ready()
            {
                WaitUntil(() => image.Source is not null && !window.FindControl<Border>("ReadingLoadingIndicator")!.IsVisible
                    && !window.FindControl<PageTurnOverlay>("PageTurnEffect")!.IsVisible
                    && typeof(MainWindow).GetField("reading", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(window) is ReadingSession state
                    && (!state.DoublePage || state.MixedLayout?.IsResolved(state.Index) == true)
                    && typeof(MainWindow).GetField("displayedPageNumbers", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(window)
                        is ValueTuple<int, int, int, int> shown && shown.Item1 == state.Index && shown.Item2 == state.SpreadStart && shown.Item3 == state.SpreadEnd);
                Layout(window);
            }
            void Open(string file) { Pump((Task)open.Invoke(window, new object[] { file })!); Ready(); }
            void Rotate(string menu) { Click(menu); Ready(); }
            int Angle() => (int)rotation.GetValue(window)!;
            void CheckCorners(string name, params SkiaSharp.SKColor[] expected)
            {
                var target = Path.Combine(Path.GetTempPath(), $"LazyCat-rotation-{name}.png");
                using (var rendered = new RenderTargetBitmap(new PixelSize((int)Math.Ceiling(image.Bounds.Width), (int)Math.Ceiling(image.Bounds.Height))))
                { rendered.Render(image); rendered.Save(target); }
                using var pixels = SkiaSharp.SKBitmap.Decode(target);
                var actual = new[] { pixels.GetPixel(pixels.Width / 4, pixels.Height / 4), pixels.GetPixel(pixels.Width * 3 / 4, pixels.Height / 4),
                    pixels.GetPixel(pixels.Width / 4, pixels.Height * 3 / 4), pixels.GetPixel(pixels.Width * 3 / 4, pixels.Height * 3 / 4) };
                Check(actual.SequenceEqual(expected), $"Rendered {name} rotation preserves all four corner colours");
            }
            Check(!right.IsEnabled, "Rotation is disabled outside reading");
            Check(!horizontal.IsEnabled && !vertical.IsEnabled, "Flips are disabled outside reading");
            Open(path);
            Check(horizontal.IsEnabled && vertical.IsEnabled && !horizontal.IsChecked && !vertical.IsChecked,
                "Single-page reading enables both flips with no initial reflection");
            Rotate("FlipHorizontalMenu");
            CheckCorners("horizontal", SkiaSharp.SKColors.Blue, SkiaSharp.SKColors.Red, SkiaSharp.SKColors.Yellow, SkiaSharp.SKColors.Green);
            Check(horizontal.ToggleType == MenuItemToggleType.None && vertical.ToggleType == MenuItemToggleType.None
                && !horizontal.IsChecked && !vertical.IsChecked && reset.IsEnabled,
                "Flips are immediate commands without checkmarks and enable Restore");
            Rotate("FlipHorizontalMenu");
            Check(image.Source is Bitmap && !horizontal.IsChecked && !reset.IsEnabled, "Repeating a flip restores the borrowed original bitmap");
            Rotate("FlipVerticalMenu");
            CheckCorners("vertical", SkiaSharp.SKColors.Green, SkiaSharp.SKColors.Yellow, SkiaSharp.SKColors.Red, SkiaSharp.SKColors.Blue);
            Rotate("FlipHorizontalMenu");
            CheckCorners("both-flips", SkiaSharp.SKColors.Yellow, SkiaSharp.SKColors.Green, SkiaSharp.SKColors.Blue, SkiaSharp.SKColors.Red);
            Rotate("ResetRotationMenu");
            Check(image.Source is Bitmap && !horizontal.IsChecked && !vertical.IsChecked && !reset.IsEnabled,
                "Restore clears both flips even without a rotation");
            Rotate("RotateRightMenu"); Rotate("FlipHorizontalMenu");
            CheckCorners("rotate-then-horizontal", SkiaSharp.SKColors.Red, SkiaSharp.SKColors.Green, SkiaSharp.SKColors.Blue, SkiaSharp.SKColors.Yellow);
            Rotate("ResetRotationMenu"); Rotate("FlipHorizontalMenu"); Rotate("RotateRightMenu");
            CheckCorners("horizontal-then-rotate", SkiaSharp.SKColors.Yellow, SkiaSharp.SKColors.Blue, SkiaSharp.SKColors.Green, SkiaSharp.SKColors.Red);
            Click("FitWidthMenu"); Ready(); window.Width += 50; Layout(window); Ready();
            CheckCorners("flip-after-fit-resize", SkiaSharp.SKColors.Yellow, SkiaSharp.SKColors.Blue, SkiaSharp.SKColors.Green, SkiaSharp.SKColors.Red);
            Rotate("ResetRotationMenu"); Click("FitMenu"); Ready();
            Check(right.IsEnabled && Angle() == 0, "Single-page reading enables temporary rotation");
            for (var i = 0; i < 4; i++) Rotate("RotateRightMenu");
            Check(Angle() == 0 && image.Source is Bitmap, "Four clockwise turns return to the original orientation");
            Rotate("RotateRightMenu");
            Check(Angle() == 90 && image.Source is RotatedPageImage && Math.Abs(image.Width / image.Height - 2) < 0.01
                && image.Width <= viewer.Viewport.Width + 1 && image.Height <= viewer.Viewport.Height + 1,
                "Clockwise rotation exchanges the fitted layout dimensions");
            CheckCorners("right", SkiaSharp.SKColors.Green, SkiaSharp.SKColors.Red, SkiaSharp.SKColors.Yellow, SkiaSharp.SKColors.Blue);
            Rotate("RotateLeftMenu");
            Check(Angle() == 0 && image.Source is Bitmap, "Opposite rotations restore the borrowed original bitmap");
            Rotate("RotateLeftMenu");
            CheckCorners("left", SkiaSharp.SKColors.Blue, SkiaSharp.SKColors.Yellow, SkiaSharp.SKColors.Red, SkiaSharp.SKColors.Green);
            Rotate("RotateRightMenu"); Rotate("RotateHalfMenu");
            CheckCorners("half", SkiaSharp.SKColors.Yellow, SkiaSharp.SKColors.Green, SkiaSharp.SKColors.Blue, SkiaSharp.SKColors.Red);
            Rotate("RotateHalfMenu"); Rotate("RotateRightMenu");
            Click("FitWidthMenu"); Ready();
            Check(Angle() == 90 && Math.Abs(image.Width - viewer.Viewport.Width) < 1,
                "Fit width uses the rotated page width and preserves rotation");
            Click("FitHeightMenu"); Ready();
            Check(Angle() == 90 && Math.Abs(image.Height - viewer.Viewport.Height) < 1 && viewer.Extent.Width > viewer.Viewport.Width,
                "Fit height exposes horizontal scrolling for a rotated landscape");
            Click("ActualSizeMenu"); Ready();
            Check(Math.Abs(image.Width * window.RenderScaling - 240) < 1 && Math.Abs(image.Height * window.RenderScaling - 120) < 1,
                "Rotated original size retains physical pixel dimensions");
            Click("NextPageMenu");
            Check(image.Source is RotatedPageImage && window.FindControl<PageTurnOverlay>("PageTurnEffect")!.IsVisible,
                "The reveal retains the rotated outgoing image in the lower layer without a pixel copy");
            Ready();
            Check(Angle() == 0 && image.Source is Bitmap, "Turning to another page clears rotation");
            Click("PreviousPageMenu"); Ready();
            Check(Angle() == 0, "Returning to a former page does not restore its rotation");
            Rotate("FlipHorizontalMenu"); Click("NextPageMenu"); Ready();
            Check(image.Source is Bitmap && !horizontal.IsChecked && !vertical.IsChecked, "Page turns clear temporary flips");
            Click("PreviousPageMenu"); Ready();
            Check(image.Source is Bitmap, "Returning to a flipped page does not restore its flip");
            Rotate("FlipVerticalMenu"); Rotate("RotateRightMenu"); Click("PageLayoutMenu"); Ready();
            Check(Angle() == 0 && !right.IsEnabled, "Double-page mode clears rotation and disables the commands");
            Check(!horizontal.IsEnabled && !vertical.IsEnabled && !horizontal.IsChecked && !vertical.IsChecked,
                "Double-page mode clears flips and disables both commands");
            Click("FlipHorizontalMenu"); Click("FlipVerticalMenu");
            Check(image.Source is Bitmap && !horizontal.IsChecked && !vertical.IsChecked,
                "Flip handlers reject direct invocation in double-page mode");
            Click("RotateRightMenu");
            Check(Angle() == 0, "Rotation handler rejects direct invocation in double-page mode");
            Click("NextPageMenu"); Ready();
            Check(!right.IsEnabled && !window.FindControl<Image>("SecondPageImage")!.IsVisible,
                "Double-page mode remains nonrotatable even on an unpaired final page");
            Click("PageLayoutMenu"); Ready(); Rotate("RotateRightMenu"); Rotate("FlipHorizontalMenu");
            Click("FolderViewMenu");
            Check(!right.IsEnabled, "Returning to previews disables rotation");
            Open(path); Check(Angle() == 0, "Reopening reading clears the temporary orientation");
            Check(image.Source is Bitmap && !horizontal.IsChecked && !vertical.IsChecked, "Reopening reading clears temporary flips");
            Open(archive); Rotate("RotateRightMenu");
            Check(Angle() == 90, "ZIP members support the same display-only rotation");
            Rotate("FlipHorizontalMenu");
            CheckCorners("archive-flip", SkiaSharp.SKColors.Red, SkiaSharp.SKColors.Green, SkiaSharp.SKColors.Blue, SkiaSharp.SKColors.Yellow);
            Click("NextPageMenu"); Ready();
            Check(Angle() == 0, "ZIP member page turns also clear rotation");
            Check(image.Source is Bitmap && !horizontal.IsChecked && !vertical.IsChecked, "ZIP member page turns clear flips");
            Check(File.ReadAllBytes(path).SequenceEqual(original) && File.ReadAllBytes(archive).SequenceEqual(archiveBytes),
                "Rotation leaves both local source pixels and archive bytes untouched");
        }
        finally { window.Close(); }
    }

    private static void CheckReadingZoomModes(string fixture)
    {
        var area = Directory.CreateDirectory(Path.Combine(fixture, "reading-zoom")).FullName;
        var portraits = Directory.CreateDirectory(Path.Combine(area, "chapter1")).FullName;
        var landscapes = Directory.CreateDirectory(Path.Combine(area, "chapter2")).FullName;
        var firstPath = Path.Combine(portraits, "page0.jpg"); var secondPath = Path.Combine(portraits, "page1.jpg");
        var widePath = Path.Combine(landscapes, "page0.jpg");
        void WriteImage(string path, int width, int height)
        {
            using var image = new SkiaSharp.SKBitmap(width, height); using var canvas = new SkiaSharp.SKCanvas(image);
            canvas.Clear(SkiaSharp.SKColors.Beige); using var paint = new SkiaSharp.SKPaint { Color = SkiaSharp.SKColors.Teal };
            for (var y = 0; y < height; y += 150) canvas.DrawRect(0, y, width, 60, paint);
            using var encoded = image.Encode(SkiaSharp.SKEncodedImageFormat.Jpeg, 90); using var output = File.Create(path); encoded.SaveTo(output);
        }
        WriteImage(firstPath, 1200, 3600); WriteImage(secondPath, 1200, 4800); WriteImage(widePath, 2400, 600);
        var archivePath = Path.Combine(area, "mixed.zip");
        using (var zip = ZipFile.Open(archivePath, ZipArchiveMode.Create))
        { zip.CreateEntryFromFile(firstPath, "0.jpg"); zip.CreateEntryFromFile(widePath, "1.jpg"); }
        var window = new MainWindow(new RecentFilesStore(Path.Combine(area, "recent.json")),
            thumbnailSettings: new ThumbnailSettingsStore(Path.Combine(area, "thumb.json")))
            { ShowInTaskbar = false, Opacity = 0, Position = new PixelPoint(-20000, -20000) };
        window.Show();
        try
        {
            var open = typeof(MainWindow).GetMethod("OpenFilePath", BindingFlags.NonPublic | BindingFlags.Instance)!;
            var history = typeof(MainWindow).GetMethod("NavigateHistory", BindingFlags.NonPublic | BindingFlags.Instance)!;
            var session = (ReadingSession)typeof(MainWindow).GetField("reading", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(window)!;
            var first = window.FindControl<Image>("PageImage")!; var second = window.FindControl<Image>("SecondPageImage")!;
            var viewer = window.FindControl<ScrollViewer>("ImageViewer")!; var reader = window.FindControl<Grid>("ReaderArea")!;
            var modeNames = new[] { "FitHeightMenu", "FitWidthMenu", "FitMenu", "ActualSizeMenu" };
            var modes = modeNames.Select(name => window.FindControl<MenuItem>(name)!).ToArray();
            var hands = (ReadingPanCursors)typeof(MainWindow).GetField("readingCursors", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(window)!;
            hands.OpenImage.Save(Path.Combine(Path.GetTempPath(), "LazyCat-grab-cursor.png"));
            hands.ClosedImage.Save(Path.Combine(Path.GetTempPath(), "LazyCat-grabbing-cursor.png"));
            void Drag(Vector delta, bool right = false)
            {
                var pointer = new Avalonia.Input.Pointer(93, PointerType.Mouse, true);
                var point = reader.TranslatePoint(new Point(100, 150), window)!.Value;
                var flags = right ? RawInputModifiers.RightMouseButton : RawInputModifiers.LeftMouseButton;
                reader.RaiseEvent(new PointerPressedEventArgs(reader, pointer, window, point, 0,
                    new PointerPointProperties(flags, right ? PointerUpdateKind.RightButtonPressed : PointerUpdateKind.LeftButtonPressed), KeyModifiers.None, 1));
                reader.RaiseEvent(new PointerEventArgs(InputElement.PointerMovedEvent, reader, pointer, window, point + delta, 1,
                    new PointerPointProperties(flags, PointerUpdateKind.Other), KeyModifiers.None));
                reader.RaiseEvent(new PointerReleasedEventArgs(reader, pointer, window, point + delta, 2,
                    new PointerPointProperties(RawInputModifiers.None, right ? PointerUpdateKind.RightButtonReleased : PointerUpdateKind.LeftButtonReleased),
                    KeyModifiers.None, right ? MouseButton.Right : MouseButton.Left));
                Check(pointer.Captured is null, "Ending a reading drag releases pointer capture");
                Layout(window);
            }
            void Click(string name) => window.FindControl<MenuItem>(name)!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            void Ready()
            {
                bool Settled() => first.Source is not null && !window.FindControl<Border>("ReadingLoadingIndicator")!.IsVisible
                    && !window.FindControl<PageTurnOverlay>("PageTurnEffect")!.IsVisible
                    && typeof(MainWindow).GetField("displayedPageNumbers", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(window)
                        is ValueTuple<int, int, int, int> shown && shown.Item1 == session.Index
                        && shown.Item2 == session.SpreadStart && shown.Item3 == session.SpreadEnd;
                WaitUntil(Settled); Layout(window);
                var sizeField = typeof(MainWindow).GetField("requestedPageSize", BindingFlags.NonPublic | BindingFlags.Instance)!;
                var getSize = typeof(MainWindow).GetMethod("GetPageDecodeSize", BindingFlags.NonPublic | BindingFlags.Instance)!;
                WaitUntil(() => Equals(sizeField.GetValue(window), getSize.Invoke(window, null))
                    && Settled()); Layout(window);
            }
            void Mode(string name) { Click(name); Ready(); }
            void Open(string path) { Pump((Task)open.Invoke(window, new object[] { path })!); Ready(); }
            void Capture(string name)
            {
                using var screenshot = new RenderTargetBitmap(new PixelSize((int)reader.Bounds.Width, (int)reader.Bounds.Height));
                screenshot.Render(reader); screenshot.Save(Path.Combine(Path.GetTempPath(), $"LazyCat-zoom-{name}.png"));
            }
            Check(modes.All(mode => !mode.IsEnabled), "All four zoom modes are disabled before reading opens");
            Check(window.FindControl<MenuItem>("CustomZoomMenu") is null,
                "The redundant custom zoom menu entry is removed while footer zoom remains available");
            Check(modes.Select(mode => mode.Header as string).SequenceEqual(new[] { "适合高度", "适合宽度", "适合窗口", "原始尺寸" }),
                "Zoom modes expose the requested height, width, window, original order");
            Open(firstPath);
            Check(modes[2].IsChecked && modes.Count(mode => mode.IsChecked) == 1, "The default window fit and four-mode selection are mutually exclusive");
            var singlePageIcon = window.FindControl<Avalonia.Controls.Shapes.Path>("SinglePageIcon")!;
            var doublePageIcon = window.FindControl<Avalonia.Controls.Shapes.Path>("DoublePageIcon")!;
            var pageLayoutButton = window.FindControl<Button>("PageLayoutButton")!;
            Check(singlePageIcon.IsVisible && !doublePageIcon.IsVisible && ToolTip.GetTip(pageLayoutButton) as string == "当前布局：单页",
                "The navigation icon and tooltip show the current single-page layout");
            Check(first.Width <= viewer.Viewport.Width + 1 && first.Height <= viewer.Viewport.Height + 1,
                "Single-page fit window stays inside both actual viewport dimensions"); Capture("window");
            Check(DecodedPageInfo.Size((Bitmap)first.Source!) == new ReadingImageSize(1200,3600)
                && ((Bitmap)first.Source!).PixelSize.Width<1200,"Window-fit decoding reduces pixels while retaining original source dimensions");
            Check(window.FindControl<Grid>("PageSpread")!.Cursor is null, "A complete fitted page has no hand affordance");
            MenuItem[] ContextZoom()
            {
                var flags = BindingFlags.Instance | BindingFlags.NonPublic;
                var target = typeof(MainWindow).GetMethod("CurrentOperationTarget", flags)!.Invoke(window, null);
                typeof(MainWindow).GetMethod("ShowFileContextMenu", flags)!.Invoke(window, new object?[] { reader, target });
                var items = reader.ContextMenu!.Items.OfType<MenuItem>().ToArray();
                Check(!items.Any(item => item.Header is string text && (text.StartsWith("当前图片：") || text.StartsWith("压缩包文件：") || text == "显示文件名")),
                    "Reading context menu omits the redundant filename item");
                return items.Single(item => item.Header as string == "缩放").Items.OfType<MenuItem>().ToArray();
            }
            var zoomOptions = ContextZoom();
            Check(zoomOptions.Select(item => item.Header as string).SequenceEqual(new[] { "适合高度", "适合宽度", "原始尺寸", "适合窗口" })
                && zoomOptions.Count(item => item.IsChecked) == 1 && zoomOptions[3].IsChecked,
                "Reading context zoom submenu exposes four modes in the requested order and marks window fit");
            zoomOptions[1].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)); Ready();
            zoomOptions = ContextZoom();
            Check(modes[1].IsChecked && zoomOptions[1].IsChecked && zoomOptions.Count(item => item.IsChecked) == 1,
                "Context zoom selection applies width fit and stays synchronized with the top menu");
            reader.ContextMenu!.Close();
            Mode("FitHeightMenu");
            Check(Math.Abs(first.Height - viewer.Viewport.Height) < 1 && Math.Abs(first.Width / first.Height - 1d / 3) < 0.001,
                "Fit height fills the actual viewport height while preserving the original portrait aspect"); Capture("height");
            Mode("FitWidthMenu");
            Check(Math.Abs(first.Width - viewer.Viewport.Width) < 1 && first.Height > viewer.Viewport.Height
                && viewer.Extent.Height > viewer.Viewport.Height, "Fit width fills the usable width and exposes vertical scrolling for a tall page");
            Check(DecodedPageInfo.Size((Bitmap)first.Source!) == new ReadingImageSize(1200, 3600)
                && ((Bitmap)first.Source!).PixelSize.Width <= 1200, "Width-fit decoding retains source dimensions and never allocates magnified pixels"); Capture("width");
            Check(window.FindControl<Grid>("PageSpread")!.Cursor is not null, "An overflowing page exposes the hand cursor");
            Check(ReferenceEquals(window.FindControl<Grid>("PageSpread")!.Cursor, hands.Open),
                "Overflowing pages use the open-palm grab cursor instead of a pointing hand");
            var dragIndex = session.Index; var dragSource = first.Source;
            Drag(new Vector(0, -90));
            Check(Math.Abs(viewer.Offset.Y - 90) < 1 && session.Index == dragIndex && ReferenceEquals(dragSource, first.Source),
                "Left dragging pans a tall page without decoding or turning it");
            var offset = viewer.Offset; Drag(new Vector(0, -40), right: true);
            Check(viewer.Offset == offset && session.Index == dragIndex, "Right dragging neither pans nor accidentally turns the page");
            Drag(new Vector(0, -10000));
            Check(Math.Abs(viewer.Offset.Y - (viewer.Extent.Height - viewer.Viewport.Height)) < 1,
                "Dragging outside the reader keeps capture and clamps at the far image edge");
            Drag(new Vector(0, 10000));
            Check(viewer.Offset.Y == 0, "Reverse dragging clamps at the start of the page");
            Mode("ActualSizeMenu");
            Check(((Bitmap)first.Source!).PixelSize == new PixelSize(1200, 3600)
                && Math.Abs(first.Width * window.RenderScaling - 1200) < 1 && Math.Abs(first.Height * window.RenderScaling - 3600) < 1,
                "Original size loads complete pixels and maps one image pixel to one physical display pixel"); Capture("original");
            Click("NextPageMenu"); Ready();
            Check(modes[2].IsChecked && first.Stretch == Stretch.Uniform && viewer.Offset == default,
                "Turning away from an original-size page restores window fit and clears the oversized offset");
            Click("PreviousPageMenu"); Ready();
            Check(modes[2].IsChecked && session.Index == 0, "Turning back also stays in window fit instead of restoring original zoom");
            Mode("FitHeightMenu"); Click("NextPageMenu"); Ready();
            Check(modes[2].IsChecked && session.Index == 1, "Turning after height fit restores window fit");
            Click("PreviousPageMenu"); Ready();
            Mode("ActualSizeMenu");
            var panX=Math.Min(60,Math.Max(0,viewer.Extent.Width-viewer.Viewport.Width));
            var panY=Math.Min(80,Math.Max(0,viewer.Extent.Height-viewer.Viewport.Height));
            Drag(new Vector(-60, -80));
            Check(Math.Abs(viewer.Offset.X-panX)<1&&Math.Abs(viewer.Offset.Y-panY)<1&&session.Index==dragIndex,
                "Original-size pages pan available axes and keep a fitting axis stationary without flipping");
            var heldPointer = new Avalonia.Input.Pointer(94, PointerType.Mouse, true);
            var heldPoint = reader.TranslatePoint(new Point(100, 100), window)!.Value;
            reader.RaiseEvent(new PointerPressedEventArgs(reader, heldPointer, window, heldPoint, 0,
                new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed), KeyModifiers.None, 1));
            Check(heldPointer.Captured == reader, "An overflowing page captures a left press for an uninterrupted drag");
            Check(ReferenceEquals(reader.Cursor, hands.Closed) && ReferenceEquals(window.FindControl<Grid>("PageSpread")!.Cursor, hands.Closed),
                "Pressing the left button immediately changes the open palm into a closed fist");
            Mode("FitWidthMenu");
            reader.RaiseEvent(new PointerReleasedEventArgs(reader, heldPointer, window, heldPoint, 1,
                new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.LeftButtonReleased), KeyModifiers.None, MouseButton.Left));
            Check(heldPointer.Captured is null && session.Index == dragIndex,
                "Changing zoom cancels the captured gesture and rejects its late release without turning");
            Check(reader.Cursor is null && ReferenceEquals(window.FindControl<Grid>("PageSpread")!.Cursor, hands.Open),
                "Cancelling a grab restores the open palm on the overflowing page");
            Mode("FitWidthMenu"); viewer.Offset = new Vector(0, 200); Layout(window);
            Check(viewer.Offset.Y > 0, "A width-fitted portrait can scroll through its full height");
            Click("NextPageMenu"); Ready();
            Check(session.Index == 1 && modes[2].IsChecked && viewer.Offset.Y == 0,
                "Page turns restore window fit after width fit and reset the new page offset");
            Open(firstPath); Mode("FitWidthMenu");
            Click("PageLayoutMenu"); Ready();
            Check(doublePageIcon.IsVisible && !singlePageIcon.IsVisible && ToolTip.GetTip(pageLayoutButton) as string == "当前布局：双页",
                "The navigation icon and tooltip follow the current double-page layout");
            Check(second.IsVisible && Math.Abs(2 * Math.Max(first.Width, second.Width) + 8 - viewer.Viewport.Width) < 1
                && Math.Abs(first.Height - second.Height) < 1,
                "Double-page fit width fits the complete spread and gap at a shared displayed height");
            Mode("FitHeightMenu");
            Check(Math.Abs(first.Height - viewer.Viewport.Height) < 1 && Math.Abs(second.Height - viewer.Viewport.Height) < 1
                && Math.Abs(first.Width / first.Height - 1d / 3) < 0.001 && Math.Abs(second.Width / second.Height - 1d / 4) < 0.001,
                "Double-page fit height preserves both natural aspect ratios at the full viewport height");
            Drag(new Vector(-70, 0));
            Check(Math.Abs(viewer.Offset.X - Math.Max(0, Math.Min(70, viewer.Extent.Width - viewer.Viewport.Width))) < 1,
                "A wide double-page spread pans horizontally as one group");
            Click("ReadingDirectionMenu"); Ready();
            Check(Math.Abs(viewer.Offset.X - Math.Max(0, viewer.Extent.Width - viewer.Viewport.Width) / 2) < 1 && viewer.Offset.Y == 0,
                "Right-to-left height fit centers the spine and remains at zero when the reader contains the spread");
            Mode("FitMenu");
            Check(first.Width + second.Width + 8 <= viewer.Viewport.Width + 1 && first.Height <= viewer.Viewport.Height + 1
                && viewer.Offset == default, "Returning to window fit contains both pages and clears obsolete scroll offsets");
            Mode("FitHeightMenu"); Open(widePath);
            Check(modes[2].IsChecked && !second.IsVisible && first.Width <= viewer.Viewport.Width + 1
                && first.Height <= viewer.Viewport.Height + 1, "Opening another image restores window fit after height fit");
            Mode("FitWidthMenu");
            Check(Math.Abs(first.Width - viewer.Viewport.Width) < 1 && first.Height < viewer.Viewport.Height,
                "A width-fitted landscape remains short rather than falling back to height fit");
            Pump((Task)history.Invoke(window, new object[] { -1 })!); Ready();
            Check(modes[2].IsChecked && second.IsVisible && session.Index == 0,
                "History restores the exact page while a changed image starts in window fit");
            Open(archivePath); Mode("FitWidthMenu");
            Check(!second.IsVisible && window.FindControl<Border>("VacantPage")!.IsVisible
                && Math.Abs(first.Width * 2 + 8 - viewer.Viewport.Width) < 1,
                "ZIP portrait before a wide image fits one page and its equal white partner around the center spine");
            Mode("ActualSizeMenu");
            Check(Math.Abs(first.Width * window.RenderScaling - 1200) < 1
                && Math.Abs(first.Height * window.RenderScaling - 3600) < 1
                && Math.Abs(first.Width - window.FindControl<Border>("VacantPage")!.Width) < 1,
                "ZIP original-size mode retains the portrait's physical dimensions and equal white partner");
            Check(modes[3].IsChecked && modes.Count(mode => mode.IsChecked) == 1,
                "Zoom menu check states stay exclusive across ZIP, layout, history, and direction changes");
            window.FindControl<TextBox>("PageJumpInput")!.Text = "2";
            window.FindControl<Button>("PageJumpButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Ready();
            Check(modes[2].IsChecked && session.Index == 1 && !second.IsVisible,
                "An exact page jump to a ZIP wide image exits temporary original-size viewing and retains one source page");
            var percentInput = window.FindControl<TextBox>("ZoomPercentInput")!;
            var presetButton = window.FindControl<Button>("ZoomPresetButton")!;
            Check(reader.Bounds.Width >= 560 && !window.FindControl<Border>("ReadingFooter")!.GetVisualDescendants().OfType<ScrollViewer>()
                .Any(scroll => scroll.HorizontalScrollBarVisibility == Avalonia.Controls.Primitives.ScrollBarVisibility.Auto),
                "The reader retains its minimum width without a horizontally scrolling footer");
            foreach (var control in new Control[] { percentInput, presetButton, window.FindControl<Button>("OpenFileButton")!, window.FindControl<TextBox>("SearchInput")! })
            {
                var originalTip = ToolTip.GetTip(control);
                var tip = new ToolTip { Content = originalTip };
                ToolTip.SetTip(control, tip); ToolTip.SetIsOpen(control, true); Dispatcher.UIThread.RunJobs();
                Check(ToolTip.GetPlacement(control) == PlacementMode.Bottom && !tip.IsHitTestVisible,
                    "Tooltips use control-relative placement and do not participate in pointer hit testing");
                ToolTip.SetIsOpen(control, false); ToolTip.SetTip(control, originalTip);
            }
            var actualPercent = first.Width * window.RenderScaling / DecodedPageInfo.Size((Bitmap)first.Source!).Width * 100;
            Check(percentInput.Text == actualPercent.ToString("0.##", System.Globalization.CultureInfo.CurrentCulture) + "%",
                "The footer shows the actual fitted percentage even when it is not a preset");
            var workArea = window.Screens.Primary!.WorkingArea;
            window.Position = workArea.Position;
            Layout(window);
            // The reader minimum can exceed a hosted desktop's width. Keep the
            // anchor on-screen so the native popup need not constrain its x position.
            var inputRight = percentInput.PointToScreen(new Point(percentInput.Bounds.Width, 0)).X;
            var anchorOverflow = Math.Max(0, inputRight + 16 - workArea.Right);
            if (anchorOverflow > 0)
            {
                window.Position = new PixelPoint(workArea.X - anchorOverflow, workArea.Y);
                Layout(window);
            }
            presetButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var zoomMenu = presetButton.ContextMenu!;
            WaitUntil(() => zoomMenu.Bounds.Width > 0 && zoomMenu.IsOpen);
            var menuX = zoomMenu.PointToScreen(default).X;
            var inputX = percentInput.PointToScreen(default).X;
            Check(Math.Abs(zoomMenu.Bounds.Width - percentInput.Bounds.Width) < .01 && Math.Abs(menuX - inputX) <= 1,
                $"The live zoom popup matches the input width and left edge (menu={menuX}/{zoomMenu.Bounds.Width}, input={inputX}/{percentInput.Bounds.Width})");
            var presets = zoomMenu.Items.OfType<MenuItem>().ToArray();
            Check(presets.All(item => item.GetVisualDescendants().OfType<Viewbox>().Any(label => label.Bounds.Width > 0)),
                "The compact zoom popup lays out every numeric label");
            Check(!zoomMenu.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Path>()
                .Any(path => path.Name == "UnifiedMenuCheck" && path.IsEffectivelyVisible),
                "The zoom popup has no visible checkmarks");
            using (var screenshot = new RenderTargetBitmap(PixelSize.FromSize(zoomMenu.Bounds.Size, 1)))
            {
                screenshot.Render(zoomMenu);
                screenshot.Save(Path.Combine(area, "zoom-presets.png"));
            }
            Check(presets[0].Header as string == actualPercent.ToString("0.##", System.Globalization.CultureInfo.CurrentCulture) + "%"
                && zoomMenu.Items.ElementAt(1) is Separator
                && presets.Skip(1).Select(item => item.Header as string).SequenceEqual(new[] { "50%", "100%", "200%", "400%", "800%", "1600%" }),
                "The zoom dropdown starts with the actual window-fit percentage and a separator before fixed presets");
            var originalZoomWidth = DecodedPageInfo.Size((Bitmap)first.Source!).Width;
            presets[^1].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)); Ready();
            Check(percentInput.Text == "1600%" && Math.Abs(first.Width * window.RenderScaling - originalZoomWidth * 16) < 1
                && ((Bitmap)first.Source!).PixelSize.Width <= originalZoomWidth
                && viewer.Extent.Width > viewer.Viewport.Width,
                "1600 percent enlarges the spread for scrolling without allocating magnified decoded pixel buffers");
            viewer.Offset=default;Layout(window);Drag(new Vector(-60,-80));
            Check(Math.Abs(viewer.Offset.X-60)<1&&Math.Abs(viewer.Offset.Y-80)<1,"A magnified spread pans both overflowing axes together");
            viewer.Offset = new Vector(100, 200); Layout(window);
            var wheelOffset = viewer.Offset;
            var wheel = new PointerWheelEventArgs(first, new Avalonia.Input.Pointer(109, PointerType.Mouse, true), window,
                new Point(100, 100), 0, new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.Other), KeyModifiers.None, new Vector(0, -1));
            first.RaiseEvent(wheel); Layout(window);
            Check(wheel.Handled && viewer.Offset == wheelOffset, "Mouse wheel input cannot scroll a magnified reading image");
            presetButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var fitOption = presetButton.ContextMenu!.Items.OfType<MenuItem>().First();
            fitOption.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)); Ready();
            Check(modes[2].IsChecked && percentInput.Text != "1600%", "The automatic percentage item restores window fit from a fixed magnification");
            void EnterPercent(string text)
            {
                percentInput.Focus(); percentInput.Text = text;
                percentInput.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
                Ready();
            }
            EnterPercent("50%");
            Check(percentInput.Text == "50%" && Math.Abs(first.Width * window.RenderScaling - originalZoomWidth * 0.5) < 1,
                "Custom reduction keeps physical percentage semantics across a mixed-aspect ZIP spread");
            EnterPercent("125%");
            Check(percentInput.Text == "125%" && Math.Abs(first.Width * window.RenderScaling - originalZoomWidth * 1.25) < 1,
                "Typing a nonpreset percentage applies the exact requested scale");
            EnterPercent("100%");
            Check(modes[3].IsChecked && percentInput.Text == "100%", "100 percent is synchronized with original-size mode");
            foreach (var invalidPercent in new[] { "NaN", "0%", "1601%" })
            {
                EnterPercent(invalidPercent);
                Check(modes[3].IsChecked && percentInput.Text == invalidPercent,
                    "Invalid zoom percentages leave the current image mode intact and remain editable");
            }
            percentInput.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
            Check(viewer.IsVisible && percentInput.Text == "100%", "Escape cancels percentage editing without leaving reading mode");
            EnterPercent("200%");
            window.FindControl<Button>("FirstPageButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Ready();
            Check(modes[2].IsChecked && percentInput.Text != "200%", "Changing the exact page clears custom zoom and displays the new actual fit percentage");
            Layout(window);
            using (var screenshot = new RenderTargetBitmap(new PixelSize((int)window.Bounds.Width, (int)window.Bounds.Height)))
            {
                window.Opacity = 1;
                try { screenshot.Render(window); screenshot.Save(Path.Combine(Path.GetTempPath(), "LazyCat-custom-zoom-footer.png")); }
                finally { window.Opacity = 0; }
            }
            window.Width = 1200; Layout(window, 1200, 600);
            using (var screenshot = new RenderTargetBitmap(new PixelSize(1200, 600)))
            {
                window.Opacity = 1;
                try { screenshot.Render(window); screenshot.Save(Path.Combine(Path.GetTempPath(), "LazyCat-custom-zoom-footer-wide.png")); }
                finally { window.Opacity = 0; }
            }
        }
        finally { window.Close(); }
    }

    private static void CheckOriginalTurnPresentation(string fixture)
    {
        var area = Directory.CreateDirectory(Path.Combine(fixture, "original-turn-presentation")).FullName;
        using (var pixels = new SkiaSharp.SKBitmap(600, 1800))
        {
            pixels.Erase(SkiaSharp.SKColors.LightSteelBlue);
            using var data = pixels.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
            for (var i = 0; i < 6; i++) { using var output = File.Create(Path.Combine(area, $"{i}.png")); data.SaveTo(output); }
        }
        var decoder = new ControlledSpreadDecoder();
        var window = new MainWindow(new RecentFilesStore(Path.Combine(area, "recent.json")), pageDecoder: decoder,
            thumbnailSettings: new ThumbnailSettingsStore(Path.Combine(area, "thumb.json")))
            { ShowInTaskbar = false, Opacity = 0, Position = new PixelPoint(-20000, -20000) };
        window.Show();
        try
        {
            var first = window.FindControl<Image>("PageImage")!; var second = window.FindControl<Image>("SecondPageImage")!;
            var viewer = window.FindControl<ScrollViewer>("ImageViewer")!;
            var completed = 0;
            void Complete()
            {
                WaitUntil(() => decoder.Requests.Count > completed);
                var request = decoder.Requests[completed++]; request.Completion.SetResult(new Bitmap(request.Location.FilePath));
            }
            void Ready() { WaitUntil(() => window.FindControl<TextBlock>("StatusText")!.Text == "阅读中"); Layout(window); }
            void Click(string name) => window.FindControl<MenuItem>(name)!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Pump((Task)typeof(MainWindow).GetMethod("OpenFilePath", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window,
                new object[] { Path.Combine(area, "0.png") })!); Complete(); Ready();
            Click("ActualSizeMenu"); Complete(); Ready(); viewer.Offset = new Vector(80, 150); Layout(window);
            var old = first.Source; var width = first.Width; var height = first.Height; var offset = viewer.Offset;
            Click("NextPageMenu");
            Check(ReferenceEquals(first.Source, old) && first.Width == width && first.Height == height && viewer.Offset == offset && first.Stretch == Stretch.None,
                "An original-size turn leaves the old image, size and pan offset unchanged during input coalescing");
            WaitUntil(() => decoder.Requests.Count > completed); Layout(window);
            Check(ReferenceEquals(first.Source, old) && first.Width == width && first.Height == height && viewer.Offset == offset
                && window.FindControl<MenuItem>("ActualSizeMenu")!.IsChecked,
                "A slow replacement never shrinks the old original image or changes its visible zoom menu early");
            Complete(); Ready();
            Check(!ReferenceEquals(first.Source, old) && first.Stretch == Stretch.Uniform && first.Height <= viewer.Viewport.Height + 1
                && viewer.Offset == default && window.FindControl<MenuItem>("FitMenu")!.IsChecked,
                "The new single page and window-fit layout replace the original together");
            Click("PageLayoutMenu"); Complete(); Complete(); Ready();
            Click("ActualSizeMenu"); Complete(); Complete(); Ready(); viewer.Offset = new Vector(100, 160); Layout(window);
            old = first.Source; var oldSecond = second.Source; width = first.Width; var secondWidth = second.Width; offset = viewer.Offset;
            Click("NextPageMenu"); Complete(); WaitUntil(() => decoder.Requests.Count > completed); Layout(window);
            Check(ReferenceEquals(first.Source, old) && ReferenceEquals(second.Source, oldSecond) && first.Width == width
                && second.Width == secondWidth && viewer.Offset == offset && first.Stretch == Stretch.None,
                "A partly prepared next spread keeps both old original pages and their scroll position intact");
            Complete(); Ready();
            Check(!ReferenceEquals(first.Source, old) && !ReferenceEquals(second.Source, oldSecond) && first.Stretch == Stretch.Uniform
                && first.Width + second.Width + 8 <= viewer.Viewport.Width + 1 && viewer.Offset == default,
                "A complete double-page replacement commits both sources, fitted geometry and scroll reset together");
            Click("ActualSizeMenu"); Complete(); Complete(); Ready(); Click("NextPageMenu");
            WaitUntil(() => decoder.Requests.Count > completed);
            window.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
            Check(viewer.IsVisible, "Ordinary return is rejected while an original-size turn is pending");
            typeof(MainWindow).GetMethod("CancelPageLoad", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, null);
            typeof(MainWindow).GetMethod("ShowFolderView", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, null);
            Complete(); Pump(Task.Delay(50));
            Check(first.Source is null && second.Source is null && window.FindControl<FileGrid>("FileList")!.IsVisible,
                "Cancelling a deferred original-size turn releases the retained spread and rejects its late replacement");
        }
        finally { window.Close(); }
    }

    private static void CheckArchiveTreeScroll(string fixture)
    {
        var area = Directory.CreateDirectory(Path.Combine(fixture, "archive-tree-scroll")).FullName;
        for (var i = 0; i < 60; i++)
            using (var zip = ZipFile.Open(Path.Combine(area, $"book{i:00}.zip"), ZipArchiveMode.Create)) zip.CreateEntry("chapter/page.jpg");
        var window = new MainWindow(new RecentFilesStore(Path.Combine(area, "recent.json")),
            thumbnailSettings: new ThumbnailSettingsStore(Path.Combine(area, "thumb.json")))
            { ShowInTaskbar = false, Opacity = 0, Position = new PixelPoint(-20000, -20000) };
        window.Show();
        try
        {
            Pump((Task)typeof(MainWindow).GetMethod("OpenDirectory", BindingFlags.NonPublic | BindingFlags.Instance,
                null, new[] { typeof(string), typeof(string) }, null)!.Invoke(window, new object?[] { area, null })!);
            var tree = window.FindControl<VirtualFolderTree>("FolderTree")!;
            var root = (FolderNode)tree.SelectedItem!; root.IsExpanded = true; Pump(root.LoadChildrenAsync());
            tree.ItemsSource = new[] { root }; Layout(window);
            var target = root.Children[35];
            var scroll = tree.GetVisualDescendants().OfType<ScrollViewer>().First();
            scroll.Offset = new Vector(0, 900); Layout(window); var offset = scroll.Offset;
            var rows = root.Children.ToArray(); var attempt = root.LoadAttempt;
            tree.SelectedItem = target;
            WaitUntil(() => window.FindControl<BreadcrumbBar>("CurrentPath")!.Text == target.Location.FilePath
                && ((ContentLocation?)typeof(MainWindow).GetField("currentDirectory", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(window))?.Matches(target.Location) == true);
            Pump(Task.Delay(180)); Layout(window);
            Check(scroll.Offset == offset && offset.Y > 0,
                "Selecting a visible archive row preserves the tree scroll offset instead of revealing its parent at the top");
            Check(ReferenceEquals(tree.SelectedItem, target) && root.Children.SequenceEqual(rows) && root.LoadAttempt == attempt && !target.IsExpanded,
                "Archive selection keeps existing tree nodes and does not refresh or auto-expand the clicked archive");
            target.IsExpanded = true; Pump(target.LoadChildrenAsync()); Layout(window);
            var chapter = target.Children.Single(); scroll.Offset = offset; Layout(window); offset = scroll.Offset;
            tree.SelectedItem = chapter;
            WaitUntil(() => window.FindControl<BreadcrumbBar>("CurrentPath")!.Text == chapter.Location.FilePath
                && ((ContentLocation?)typeof(MainWindow).GetField("currentDirectory", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(window))?.Matches(chapter.Location) == true);
            Pump(Task.Delay(100)); Layout(window);
            Check(ReferenceEquals(tree.SelectedItem, chapter) && scroll.Offset == offset,
                "Selecting a folder within an archive also keeps the tree's visible position");
        }
        finally { window.Close(); }
    }

    private sealed class InspectingTreeIcons : ISystemIconProvider
    {
        public List<ContentItem> Items { get; } = new();
        public Task<Bitmap?> ReadAsync(ContentItem item, CancellationToken token)
        {
            Items.Add(item);
            return Task.FromResult<Bitmap?>(new RenderTargetBitmap(new PixelSize(2, 2)));
        }
    }

    private static void CheckWindowPreferences(string fixture)
    {
        var area = Directory.CreateDirectory(Path.Combine(fixture, "window-preferences")).FullName;
        var path = Path.Combine(area, "window.json");
        var store = new WindowSettingsStore(path);
        File.WriteAllText(path, """
            {"Width":980,"Height":680,"TreeVisible":false,"PropertiesVisible":false,"NavigationVisible":false,
             "TreeWidth":312,"PropertiesWidth":274,"PropertiesHeight":224,"SidebarLayoutVersion":1}
            """);
        MainWindow Create() => new(new RecentFilesStore(Path.Combine(area, "recent.json")),
            sortSettings: new SortSettingsStore(Path.Combine(area, "sort.json")),
            thumbnailSettings: new ThumbnailSettingsStore(Path.Combine(area, "thumbs.json")),
            themeSettings: new ThemeSettingsStore(Path.Combine(area, "theme.json")),
            playbackSettings: new PlaybackSettingsStore(Path.Combine(area, "playback.json")), windowSettings: store)
            { ShowInTaskbar = false, Opacity = 0 };
        var flags = BindingFlags.Instance | BindingFlags.NonPublic;
        void Toggle(MainWindow owner, string name) => typeof(MainWindow).GetMethod(name, flags)!.Invoke(owner,
            name == "ToggleSidebar" ? null : new object?[] { null, new RoutedEventArgs() });
        void Settled() => Pump(Task.Delay(150));
        void CheckHidden(MainWindow owner)
        {
            var grid = owner.FindControl<Grid>("ContentGrid")!;
            Check(!owner.FindControl<Control>("Sidebar")!.IsEffectivelyVisible && !owner.FindControl<Control>("PropertiesSidebar")!.IsEffectivelyVisible
                && owner.FindControl<Control>("NavigationBar")!.IsEffectivelyVisible && grid.ColumnDefinitions[0].ActualWidth == 52
                && grid.ColumnDefinitions[1].ActualWidth == 0 && grid.ColumnDefinitions.Count == 3
                && !owner.FindControl<Grid>("SidebarHost")!.IsVisible
                && owner.FindControl<Grid>("ReaderArea")!.TranslatePoint(default, grid)!.Value.X == 52 && owner.FindControl<Control>("SidebarRail")!.IsEffectivelyVisible,
                "Collapsed panels preserve only the permanent rail and remove the content divider");
        }
        void CheckStartup(MainWindow owner)
        {
            Check(owner.FindControl<Control>("SidebarHost")!.IsEffectivelyVisible
                && owner.FindControl<TabControl>("SidebarTabs")!.SelectedIndex == 0
                && owner.FindControl<Control>("SidebarRail")!.IsEffectivelyVisible
                && owner.FindControl<Control>("NavigationBar")!.IsEffectivelyVisible,
                "Startup restores Files and the toolbar even when legacy preferences hid both");
        }
        var window = Create();
        try
        {
            window.Show(); Settled(); CheckStartup(window);
            Toggle(window, "ToggleSidebar"); Settled(); CheckHidden(window);
            Toggle(window, "ToggleSidebar"); Settled();
            Check(Math.Abs(window.FindControl<Grid>("ContentGrid")!.ColumnDefinitions[0].ActualWidth - 352) < 1,
                "Showing the restored tree clamps the saved legacy width to include the permanent rail");
            Toggle(window, "ToggleSidebar");
            Toggle(window, "TogglePropertiesClick"); Settled();
            Check(Math.Abs(window.FindControl<Grid>("ContentGrid")!.ColumnDefinitions[0].ActualWidth - 352) < 1,
                "Showing restored properties uses the unified sidebar width");
            var sidebarRows = window.FindControl<Grid>("SidebarHost")!.RowDefinitions;
            Check(Math.Abs(window.FindControl<Border>("PropertiesCard")!.Bounds.Height - 224) < 1,
                "Showing both sidebar modules restores the saved property-card height");
            typeof(MainWindow).GetField("propertiesHeight", flags)!.SetValue(window, 206d);
            typeof(MainWindow).GetMethod("UpdateSidebarLayout", flags)!.Invoke(window, null); Settled();
            typeof(MainWindow).GetMethod("SaveWindowPreferences", flags)!.Invoke(window, null);
            Check(Math.Abs(store.Load().PropertiesHeight - 206) < 1,
                "Resizing the bottom property card persists height separately from the legacy inspector width");
            var expandedMinimumWidth = window.MinWidth;
            Toggle(window, "TogglePropertiesClick");
            Toggle(window, "ToggleSidebar");
            // Place the normal window inside the actual work area. Reopening intentionally
            // clamps a partly off-screen window, so that case belongs in the fit check below.
            var testScreen = window.Screens.ScreenFromWindow(window)!;
            var work = testScreen.WorkingArea;
            var testScale = OperatingSystem.IsMacOS() ? window.DesktopScaling : testScreen.Scaling;
            window.Width = Math.Max(expandedMinimumWidth, Math.Min(1800, window.MaxWidth - 80));
            window.Height = Math.Max(window.MinHeight, Math.Min(900, window.MaxHeight - 80));
            Settled();
            var testFrame = window.FrameSize ?? window.ClientSize;
            window.Position = new PixelPoint(
                work.X + Math.Clamp(work.Width - (int)Math.Ceiling(testFrame.Width * testScale) - 4, 0, 40),
                work.Y + Math.Clamp(work.Height - (int)Math.Ceiling(testFrame.Height * testScale) - 4, 0, 40));
            Settled();
            var size = window.ClientSize; var position = window.Position;
            window.Close(); Settled();
            var saved = store.Load();
            Check(!saved.TreeVisible && !saved.PropertiesVisible
                && Math.Abs(saved.Width - size.Width) < 2 && Math.Abs(saved.Height - size.Height) < 2
                && saved.X == position.X && saved.Y == position.Y,
                "Closing persists explicit panel choices and the current normal window geometry");
            window = Create(); window.Show(); Settled(); CheckStartup(window);
            Check(Math.Abs(window.ClientSize.Width - size.Width) < 2 && Math.Abs(window.ClientSize.Height - size.Height) < 2
                && window.Position == position,
                $"Reopening restores native window geometry (expected {size} at {position}, actual {window.ClientSize} at {window.Position})");
            window.WindowState = WindowState.Maximized; Settled();
            window.Close(); Settled(); saved = store.Load();
            Check(saved.Maximized && Math.Abs(saved.Width - size.Width) < 2 && Math.Abs(saved.Height - size.Height) < 2,
                "Closing maximized preserves the normal restore size rather than saving desktop dimensions");
            window = Create(); window.Show(); Settled();
            Check(window.WindowState == WindowState.Maximized, "A maximized window reopens maximized");
            window.WindowState = WindowState.Normal; Settled();
            Check(Math.Abs(window.ClientSize.Width - size.Width) < 2 && Math.Abs(window.ClientSize.Height - size.Height) < 2,
                $"Leaving restored maximization recovers the earlier normal window dimensions (expected {size}, actual {window.ClientSize}, bounds {window.Bounds}, state {window.WindowState})");
            var scale = window.DesktopScaling;
            typeof(MainWindow).GetMethod("FitWindowToWorkArea", flags)!.Invoke(window,
                new object[] { new PixelRect(100, 100, (int)(640 * scale), (int)(400 * scale)), scale, true });
            Settled();
            Check(window.FrameSize is { } frame && frame.Width <= 641 && frame.Height <= 401,
                "A smaller work area constrains the complete window including native decorations");
        }
        finally { window.Close(); Dispatcher.UIThread.RunJobs(); }
        File.WriteAllText(path, "{invalid");
        Check(store.Load(new WindowSettings(TreeWidth: 240)).TreeWidth == 240,
            "Damaged window settings fall back to platform defaults without preventing startup");
        store.Save(new WindowSettings(TreeWidth: 352, PropertiesHeight: 220));
        window = Create();
        try
        {
            window.Show(); Settled();
            Check(Math.Abs(window.FindControl<Border>("PropertiesCard")!.Bounds.Height - 320) < 1,
                "A legacy saved height of 220 upgrades to the same 320 height as the preview");
            window.Close(); Settled();
            Check(store.Load().SidebarLayoutVersion == 1 && Math.Abs(store.Load().PropertiesHeight - 320) < 1,
                "Saving marks the upgraded layout so future user heights are not migrated again");
        }
        finally { window.Close(); Dispatcher.UIThread.RunJobs(); }
        store.Save(new WindowSettings(PropertiesHeight: 206, SidebarLayoutVersion: 1));
        window = Create();
        try
        {
            window.Show(); Settled();
            Check(Math.Abs(window.FindControl<Border>("PropertiesCard")!.Bounds.Height - 206) < 1,
                "A height resized after the layout upgrade restores without being reset to 320");
        }
        finally { window.Close(); Dispatcher.UIThread.RunJobs(); }
        store.Save(new WindowSettings(TreeWidth: 80));
        window = Create();
        try
        {
            window.Show(); Settled();
            Check(Math.Abs(window.FindControl<Grid>("ContentGrid")!.ColumnDefinitions[0].ActualWidth - 352) < 1,
                "A previously saved narrow sidebar restores with enough width to show properties");
            window.Close(); Settled();
            Check(Math.Abs(store.Load().TreeWidth - 352) < 1,
                "Closing saves the usable restored sidebar width rather than the old narrow value");
        }
        finally { window.Close(); Dispatcher.UIThread.RunJobs(); }
    }

    private static void CheckMenuGlyphs()
    {
        var window = new MainWindow(new RecentFilesStore(Path.Combine(Path.GetTempPath(), "LazyCat-menu-" + Guid.NewGuid(), "recent.json")))
            { ShowInTaskbar = false, Opacity = 0, Position = new PixelPoint(-20000, -20000) };
        window.Show(); Layout(window);
        var check = new MenuItem { Header = "勾选项目", ToggleType = MenuItemToggleType.CheckBox, IsChecked = true };
        var radio = new MenuItem { Header = "单选项目", ToggleType = MenuItemToggleType.Radio, IsChecked = true };
        var submenu = new MenuItem { Header = "子菜单", ItemsSource = new[] { new MenuItem { Header = "子项目" } } };
        var menu = new ContextMenu { ItemsSource = new[] { check, radio, submenu } };
        var host = window.FindControl<Border>("StatusBar")!; host.ContextMenu = menu;
        try
        {
            menu.Open(host); Dispatcher.UIThread.RunJobs();
            foreach (var item in new[] { check, radio })
            {
                WaitUntil(() => item.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Path>().Any(path => path.Name == "UnifiedMenuCheck"));
                Check(item.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Path>().Any(path => path.Name == "UnifiedMenuCheck" && path.Stroke is not null),
                    "Checkbox and radio menus share the outlined vector checkmark");
            }
            var arrow = submenu.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Path>().Single(path => path.Name == "PART_ChevronPath");
            foreach (var state in new[] { "normal", "selected", "open", "pressed", "disabled" })
            {
                submenu.IsSelected = state == "selected"; submenu.IsEnabled = state != "disabled";
                submenu.IsSubMenuOpen = state == "open";
                ((IPseudoClasses)submenu.Classes).Set(":pressed", state == "pressed");
                Dispatcher.UIThread.RunJobs();
                Console.WriteLine($"Menu chevron {state}: {arrow.Width}x{arrow.Height}; fill={arrow.Fill}; stroke={arrow.Stroke}; data={arrow.Data}");
                Check(arrow.Fill is null && arrow.Stroke is not null && arrow.Width == 4 && arrow.Height == 8,
                    "Menu chevrons remain outlined in state: " + state);
            }
            submenu.IsEnabled = true; submenu.IsSelected = false;
            check.IsChecked = false; Dispatcher.UIThread.RunJobs();
            Check(!check.GetVisualDescendants().OfType<ContentControl>().Single(control => control.Name == "PART_ToggleIconPresenter").IsVisible,
                "Unchecking a menu item hides its custom checkmark");
            check.IsChecked = true; Dispatcher.UIThread.RunJobs();
            if (menu.GetVisualRoot() is Control popup)
            {
                using var preview = new RenderTargetBitmap(new PixelSize((int)Math.Ceiling(popup.Bounds.Width), (int)Math.Ceiling(popup.Bounds.Height)));
                preview.Render(popup); preview.Save(Path.Combine(Path.GetTempPath(), "LazyCat-menu-glyphs.png"));
            }
        }
        finally { menu.Close(); window.Close(); }
    }

    private static void CheckTreePresentation(string fixture)
    {
        var area = Directory.CreateDirectory(Path.Combine(fixture, "tree-presentation")).FullName;
        foreach (var name in new[] { "10-folder", "2-folder", "z.zip" }) Directory.CreateDirectory(Path.Combine(area, name));
        foreach (var name in new[] { "1.zip", "3.cbz" })
            using (var zip = ZipFile.Open(Path.Combine(area, name), ZipArchiveMode.Create)) zip.CreateEntry("chapter/page.jpg");
        var sources = new ContentSources(new ZipContentSource(), new LocalContentSource());
        var node = new FolderNode("root", ContentLocation.Local(area), sources); Pump(node.LoadChildrenAsync());
        var expected = new[] { "2-folder", "10-folder", "z.zip", "1.zip", "3.cbz" };
        Check(node.Children.Select(child => child.Name).SequenceEqual(expected),
            "The tree always sorts folders first and archives last, naturally ascending within each kind");
        var archive = node.Children.Single(child => child.Name == "1.zip");
        Check(ReferenceEquals(archive.IconData, FolderTreeIcons.Archive.Data)
            && ReferenceEquals(node.Children[0].IconData, FolderTreeIcons.Folder.Data)
            && !node.Children[2].IsArchiveRoot,
            "Archive roots have archive icons while ordinary folders, including a .zip-named directory, keep folder icons");
        var drive = new FolderNode("disk", ContentLocation.Local(Path.GetPathRoot(area)!), sources);
        Check(drive.IsDriveRoot && (OperatingSystem.IsWindows() ? drive.IconData is null
            : ReferenceEquals(drive.IconData, FolderTreeIcons.Disk.Data)), "Windows drive roots omit vector artwork and retain native disk identity");
        if (OperatingSystem.IsWindows())
        {
            var native = typeof(PlatformSystemIconProvider).GetNestedType("WindowsIcon", BindingFlags.NonPublic)!;
            using var fallback = (Bitmap?)native.GetMethod("ReadDriveFallback", BindingFlags.Static | BindingFlags.NonPublic)!
                .Invoke(null, new object[] { drive.Location.FilePath });
            Check(fallback is not null, "Windows drive fallback returns a native drive icon without a generic folder lookup");
            fallback!.Save(Path.Combine(Path.GetTempPath(), "LazyCat-drive-fallback.png"));
        }
        var deferredIcons = new DeferredIcons(); using var recycledIcons = new TreeSystemIconLoader(deferredIcons);
        var recycledImage = new Image();
        recycledIcons.Attach(recycledImage, node.Children[0]); recycledIcons.Attach(recycledImage, drive);
        if (OperatingSystem.IsWindows())
        {
            deferredIcons.Requests[0].Result.SetResult(new RenderTargetBitmap(new PixelSize(2, 2))); Pump(Task.Delay(20));
            recycledIcons.Refresh(); recycledIcons.Attach(recycledImage, drive);
            var secondDriveImage = new Image(); recycledIcons.Attach(secondDriveImage, drive);
            Check(deferredIcons.Requests.Count == 1 && recycledImage.Source is Bitmap
                && ReferenceEquals(secondDriveImage.Source, recycledImage.Source),
                "Windows drives share one native default icon after recycling, late folder results and refresh");
        }
        else
        {
            var driveBitmap = new RenderTargetBitmap(new PixelSize(3, 3));
            deferredIcons.Requests[1].Result.SetResult(driveBitmap); WaitUntil(() => ReferenceEquals(recycledImage.Source, driveBitmap));
            deferredIcons.Requests[0].Result.SetResult(new RenderTargetBitmap(new PixelSize(2, 2))); Pump(Task.Delay(20));
            Check(ReferenceEquals(recycledImage.Source, driveBitmap), "A late folder icon cannot replace a recycled drive row icon");
        }
        Pump(archive.LoadChildrenAsync());
        Check(archive.Children.Single().Name == "chapter" && ReferenceEquals(archive.Children.Single().IconData, FolderTreeIcons.Folder.Data),
            "Folders inside an archive use folder icons rather than the archive-root icon");
        var icons = new InspectingTreeIcons(); using var loader = new TreeSystemIconLoader(icons);
        var diskImage = new Image(); var folderImage = new Image(); var archiveImage = new Image();
        loader.Attach(diskImage, drive); loader.Attach(folderImage, node.Children[0]); loader.Attach(archiveImage, archive);
        var nativeDriveCount = OperatingSystem.IsWindows() ? 0 : 1;
        WaitUntil(() => diskImage.Source is Bitmap && archiveImage.Source is Bitmap);
        Check(icons.Items.Count == nativeDriveCount + 2 && icons.Items[nativeDriveCount].IsDirectory
            && !icons.Items[^1].IsDirectory && icons.Items[^1].Location == ContentLocation.Local(archive.Location.FilePath)
            && diskImage.Source is Bitmap
            && archiveImage.Source is Bitmap,
            "Windows drives use a shared native stock icon; other tree icons retain directory and physical archive requests");
        var insertedPath = Directory.CreateDirectory(Path.Combine(area, "4-folder")).FullName;
        Pump(node.GetNavigationChildAsync(ContentLocation.Local(insertedPath)));
        Check(node.Children.Select(child => child.Name).SequenceEqual(new[] { "2-folder", "4-folder", "10-folder", "z.zip", "1.zip", "3.cbz" }),
            "Explicitly inserted tree nodes retain folder-first natural ordering");
        Pump(node.RefreshLoadedAsync(CancellationToken.None));
        Check(node.Children.Take(4).All(child => !child.IsArchiveRoot) && node.Children.Skip(4).All(child => child.IsArchiveRoot),
            "Refreshing an expanded tree preserves its independent folder/archive grouping");

        var window = new MainWindow(new RecentFilesStore(Path.Combine(area, "recent.json")),
            thumbnailSettings: new ThumbnailSettingsStore(Path.Combine(area, "thumb.json")),
            locationProvider: () => new[] { new BrowserLocation("图标测试", area) })
            { ShowInTaskbar = false, Opacity = 0, Position = new PixelPoint(-20000, -20000) };
        window.Show();
        try
        {
            Pump((Task)typeof(MainWindow).GetMethod("OpenDirectory", BindingFlags.NonPublic | BindingFlags.Instance,
                null, new[] { typeof(string), typeof(string) }, null)!.Invoke(window, new object?[] { area, null })!);
            var tree = window.FindControl<VirtualFolderTree>("FolderTree")!;
            var selected = (FolderNode)tree.SelectedItem!; selected.IsExpanded = true; Pump(selected.LoadChildrenAsync()); Layout(window);
            var before = selected.Children.ToArray();
            var menu = window.FindControl<MenuItem>("SortMenu")!;
            foreach (var label in new[] { "降序", "大小", "类型" })
                menu.Items.OfType<MenuItem>().Single(item => item.Header as string == label).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Check(selected.Children.SequenceEqual(before) && before.Select(child => child.Name).SequenceEqual(node.Children.Select(child => child.Name)),
                "View-menu descending, size and type sorting leave the left tree order untouched");
            // Focus the real row template on this fixture so folders and both
            // archive roots are visible instead of unrelated expanded ancestors.
            tree.ItemsSource = new[] { selected }; tree.Background = Brushes.White; Layout(window);
            if (OperatingSystem.IsWindows() || OperatingSystem.IsMacOS())
            {
                var visible = (HashSet<Image>)typeof(MainWindow).GetField("visibleTreeIcons", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(window)!;
                var images = tree.GetVisualDescendants().OfType<Image>().Where(image => image.Name == "TreeSystemIcon"
                    && visible.Contains(image) && image.DataContext is FolderNode { IsSection: false, IsPlaceholder: false } row
                    && (row.Location.IsLocal || row.IsArchiveRoot)).ToArray();
                WaitUntil(() => images.Length > 0 && images.All(image => image.Source is Bitmap));
                Check(images.All(image => image.Source is Bitmap), "Visible tree rows load native system icons on this platform");
                Check(images.Count(image => image.DataContext is FolderNode { IsArchiveRoot: true }) == 2,
                    "ZIP and CBZ tree roots both display their native archive icons");
                if (OperatingSystem.IsWindows())
                {
                    var archivePixels = images.Where(image => image.DataContext is FolderNode { IsArchiveRoot: true }).Select(image =>
                    {
                        using var saved = new MemoryStream(); ((Bitmap)image.Source!).Save(saved); return saved.ToArray();
                    }).ToArray();
                    Check(archivePixels[0].SequenceEqual(archivePixels[1]),
                        "Unassociated CBZ files use the same archive type artwork as ZIP instead of a blank file icon");
                }
            }
            using var screenshot = new RenderTargetBitmap(new PixelSize((int)tree.Bounds.Width, (int)tree.Bounds.Height));
            screenshot.Render(tree); screenshot.Save(Path.Combine(Path.GetTempPath(), "LazyCat-tree-icons.png"));
        }
        finally { window.Close(); }
    }

    private static void CheckReadingCache(string fixture)
    {
        // This suite drives the cache policy itself. Keep ambient OS pressure
        // from suppressing the speculative reads that it is about to assert.
        var wasUnderPressure = ResourceBudget.Shared.UnderPressure;
        ResourceBudget.Shared.UpdatePressure(0, 100, 0);
        try { CheckReadingCacheWithAvailableResources(fixture); }
        finally { ResourceBudget.Shared.UpdatePressure(wasUnderPressure ? 100 : 0, 100, 0); }
    }

    private static void CheckReadingCacheWithAvailableResources(string fixture)
    {
        var area = Directory.CreateDirectory(Path.Combine(fixture, "reading-cache")).FullName;
        var pages = Enumerable.Range(0, 8).Select(i => new ContentItem(ContentLocation.Local(Path.Combine(area, $"{i}.bmp")), $"{i}.bmp", false, null)).ToArray();
        foreach (var page in pages) File.Copy(Path.Combine(fixture, "dimensions.bmp"), page.Location.FilePath);
        var decoder = new ImagePageDecoder(new ContentSources(new LocalContentSource()));
        var size = new PageDecodeSize(256, 384);
        using (var cache = new ReadingPageCache(decoder))
        {
            cache.Configure(pages, 0, 0, size, 1);
            var first = cache.ReadAsync(pages[0].Location, size, CancellationToken.None); Pump(first);
            using var firstLease = first.Result;
            cache.StartPrefetch(); WaitUntil(() => cache.Count == 6);
            Check(cache.DecodeCount == 6 && cache.CachedBytes == 144, "The reading window preloads at most six decoded pages and accounts for pixel memory");
            var count = cache.DecodeCount;
            var hit = cache.ReadAsync(pages[1].Location, size, CancellationToken.None);
            Check(hit.IsCompletedSuccessfully, "A prepared next page is available synchronously without waiting for image decoding");
            using var hitLease = hit.Result;
            Check(cache.DecodeCount == count && cache.HitCount > 0, "Cache hits reuse decoded images without reopening source streams");
            var original = cache.ReadAsync(pages[1].Location, default, CancellationToken.None); Pump(original); using var originalLease = original.Result;
            Check(cache.DecodeCount == count + 1, "Original-size and fitted-page cache keys cannot accidentally share reduced-resolution images");
            File.SetLastWriteTimeUtc(pages[1].Location.FilePath, File.GetLastWriteTimeUtc(pages[1].Location.FilePath).AddSeconds(5));
            var changed = cache.ReadAsync(pages[1].Location, size, CancellationToken.None); Pump(changed); using var changedLease = changed.Result;
            Check(cache.DecodeCount == count + 1 && FilePlaceholderPages.IsSourceChanged(changedLease.Bitmap),
                "Changing a physical file replaces its cached pixels with a file icon until explicit refresh");
            cache.Configure(pages, 3, 4, size, -1);
            Check(cache.Count <= 6, "Double-page reverse navigation reconfigures a bounded neighbouring window");
            cache.Clear(); Check(cache.Count == 0 && cache.CachedBytes == 0, "Leaving reading clears cached ownership and memory accounting");
            using var saved = new MemoryStream(); firstLease.Bitmap.Save(saved);
            Check(saved.Length > 0, "Clearing the cache does not dispose a bitmap still held by the display");
        }
        using (var cache = new ReadingPageCache(decoder, budget: 48))
        {
            var held = cache.ReadAsync(pages[0].Location, size, CancellationToken.None); Pump(held); using var display = held.Result;
            for (var i = 1; i < 4; i++) { var read = cache.ReadAsync(pages[i].Location, size, CancellationToken.None); Pump(read); read.Result.Dispose(); }
            Check(cache.Count <= 2 && cache.CachedBytes <= 48, "The byte budget evicts pages even before the six-image limit");
            cache.Dispose(); using var saved = new MemoryStream(); display.Bitmap.Save(saved);
            Check(saved.Length > 0, "Evicted and disposed-cache pages remain valid until their final display lease is released");
        }
        using (var cache = new ReadingPageCache(decoder, budget: 48))
        {
            cache.Configure(pages, 0, 0, size, 1);
            var read = cache.ReadAsync(pages[0].Location, size, CancellationToken.None); Pump(read); read.Result.Dispose();
            cache.StartPrefetch(); WaitUntil(() => cache.Count == 2); Pump(Task.Delay(30));
            var next = cache.ReadAsync(pages[1].Location, size, CancellationToken.None);
            Check(cache.Count == 2 && cache.CachedBytes == 48 && cache.DecodeCount == 2 && next.IsCompletedSuccessfully,
                "When the budget is full, distant prefetch stops instead of evicting the prepared nearest next page");
            Pump(next); next.Result.Dispose();
        }
        using (var cache = new ReadingPageCache(decoder, budget: 16))
        {
            cache.Configure(pages, 0, 0, default, 1);
            var read = cache.ReadAsync(pages[0].Location, default, CancellationToken.None); Pump(read); using var display = read.Result;
            cache.StartPrefetch(); Pump(Task.Delay(30));
            Check(cache.Count == 0 && cache.CachedBytes == 0 && cache.DecodeCount == 1,
                "An original image exceeding the budget is display-only and stops speculative oversized decodes");
        }
        var controlled = new ControlledSpreadDecoder();
        using (var cache = new ReadingPageCache(controlled))
        {
            void Complete(int i) => controlled.Requests[i].Completion.SetResult(new Bitmap(controlled.Requests[i].Location.FilePath));
            cache.Configure(pages, 0, 0, size, 1);
            var first = cache.ReadAsync(pages[0].Location, size, CancellationToken.None);
            WaitUntil(() => controlled.Requests.Count == 1); Complete(0); Pump(first); first.Result.Dispose();
            cache.StartPrefetch(); WaitUntil(() => controlled.Requests.Count == 2);
            cache.Configure(pages, 1, 1, size, 1);
            var promoted = cache.ReadAsync(pages[1].Location, size, CancellationToken.None); Complete(1); Pump(promoted); promoted.Result.Dispose();
            Check(controlled.Requests.Count == 2, "Turning into an in-flight prefetched page promotes the same decode instead of starting a duplicate");
            cache.StartPrefetch(); WaitUntil(() => controlled.Requests.Count == 3);
            cache.Configure(pages, 6, 6, size, 1);
            var jump = cache.ReadAsync(pages[6].Location, size, CancellationToken.None);
            WaitUntil(() => controlled.Requests.Count == 4); Complete(2); Complete(3); Pump(jump); jump.Result.Dispose();
            Check(cache.Count == 1 && controlled.Requests[3].Location == pages[6].Location,
                "A distant jump cancels irrelevant prefetch and refuses to cache its late result");
        }
        var pausedDecoder = new ControlledSpreadDecoder();
        using (var cache = new ReadingPageCache(pausedDecoder))
        {
            void Complete(int i) => pausedDecoder.Requests[i].Completion.SetResult(new Bitmap(pausedDecoder.Requests[i].Location.FilePath));
            cache.Configure(pages, 0, 0, size, 1);
            var read = cache.ReadAsync(pages[0].Location, size, CancellationToken.None);
            WaitUntil(() => pausedDecoder.Requests.Count == 1); Complete(0); Pump(read); read.Result.Dispose();
            cache.StartPrefetch(); WaitUntil(() => pausedDecoder.Requests.Count == 2);
            cache.PauseNavigationReads();
            Check(pausedDecoder.Requests[1].Token.IsCancellationRequested && cache.Count == 1,
                "Rapid-navigation suspension cancels even a useful in-flight prefetch while retaining completed cached pages");
            Complete(1); Pump(Task.Delay(40)); cache.StartPrefetch(); Pump(Task.Delay(40));
            Check(pausedDecoder.Requests.Count == 2 && cache.Count == 1,
                "A paused cache rejects late speculative images and cannot restart prefetch during animation-only navigation");
            cache.Configure(pages, 4, 4, size, 1);
            var final = cache.ReadAsync(pages[4].Location, size, CancellationToken.None);
            WaitUntil(() => pausedDecoder.Requests.Count == 3); Complete(2); Pump(final); final.Result.Dispose();
            Check(cache.Count == 1 && pausedDecoder.Requests[2].Location == pages[4].Location,
                "After navigation becomes quiet the cache resumes only for the final requested page");
        }
        var window = new MainWindow(new RecentFilesStore(Path.Combine(area, "recent.json")),
            thumbnailSettings: new ThumbnailSettingsStore(Path.Combine(area, "thumb.json")))
            { ShowInTaskbar = false, Opacity = 0, Position = new PixelPoint(-20000, -20000) };
        window.Show();
        try
        {
            var open = typeof(MainWindow).GetMethod("OpenFilePath", BindingFlags.NonPublic | BindingFlags.Instance)!;
            Pump((Task)open.Invoke(window, new object[] { pages[0].Location.FilePath })!); Layout(window);
            var cache = (ReadingPageCache)typeof(MainWindow).GetField("pageCache", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(window)!;
            var requestedSize = typeof(MainWindow).GetField("requestedPageSize", BindingFlags.NonPublic | BindingFlags.Instance)!;
            var actualSize = typeof(MainWindow).GetMethod("GetPageDecodeSize", BindingFlags.NonPublic | BindingFlags.Instance)!;
            WaitUntil(() => cache.Count == 6 && Equals(requestedSize.GetValue(window), actualSize.Invoke(window, null))
                && window.FindControl<TextBlock>("StatusText")!.Text == "阅读中");
            var count = cache.DecodeCount; var hits = cache.HitCount;
            window.FindControl<MenuItem>("NextPageMenu")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Check(window.FindControl<PageTurnOverlay>("PageTurnEffect")!.IsVisible,
                "Production page turns acknowledge input through the enabled spine-turn animation");
            WaitUntil(() => window.FindControl<TextBlock>("StatusText")!.Text == "阅读中");
            Check(window.FindControl<Image>("PageImage")!.Source is not null && cache.HitCount > hits
                && !window.FindControl<Border>("ReadingLoadingIndicator")!.IsVisible,
                "The production reader reuses cached next pages during the spine animation without foreground decoding");
            Check(cache.DecodeCount <= count + 1, "Foreground cache-hit navigation avoids decoding again while only a new distant neighbour may prefetch");
            window.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
            Check(cache.Count == 0 && cache.CachedBytes == 0, "Returning from the production reader releases its prefetched cache");
        }
        finally { window.Close(); }
        CheckLargePageCache(area);
    }

    private static void CheckLargePageCache(string area)
    {
        var path = Path.Combine(area, "large.jpg");
        using (var image = new SkiaSharp.SKBitmap(4800, 7200))
        {
            using var canvas = new SkiaSharp.SKCanvas(image);
            canvas.Clear(SkiaSharp.SKColors.White);
            using var paint = new SkiaSharp.SKPaint { Color = SkiaSharp.SKColors.SteelBlue };
            for (var y = 0; y < 7200; y += 80) canvas.DrawRect(0, y, 4800, 40, paint);
            using var encoded = image.Encode(SkiaSharp.SKEncodedImageFormat.Jpeg, 90);
            using var output = File.Create(path); encoded.SaveTo(output);
        }
        var decoder = new ImagePageDecoder(new ContentSources(new LocalContentSource()));
        var timer = Stopwatch.StartNew();
        var original = decoder.DecodeAsync(ContentLocation.Local(path), CancellationToken.None); Pump(original);
        var originalMs = timer.Elapsed.TotalMilliseconds;
        long originalBytes;
        using (var bitmap = original.Result) originalBytes = (long)bitmap.PixelSize.Width * bitmap.PixelSize.Height * 4;
        var size = new PageDecodeSize(1280, 800);
        timer.Restart(); var reduced = decoder.DecodeAsync(ContentLocation.Local(path), CancellationToken.None, size); Pump(reduced);
        var fittedMs = timer.Elapsed.TotalMilliseconds;
        long fittedBytes;
        using (var bitmap = reduced.Result)
        {
            fittedBytes = (long)bitmap.PixelSize.Width * bitmap.PixelSize.Height * 4;
            Check(bitmap.PixelSize.Width <= 1280 && bitmap.PixelSize.Height <= 801 && fittedBytes < originalBytes / 20,
                "Large fitted pages decode to viewport-sized bitmaps rather than retaining full-resolution pixel buffers");
        }
        var axisBytes = new Dictionary<string, double>();
        foreach (var mode in new[] { (Name: "height", Size: new PageDecodeSize(int.MaxValue, 800)),
            (Name: "width", Size: new PageDecodeSize(1280, int.MaxValue)) })
        {
            var read = decoder.DecodeAsync(ContentLocation.Local(path), CancellationToken.None, mode.Size); Pump(read);
            using var page = read.Result;
            axisBytes[mode.Name] = (long)page.PixelSize.Width * page.PixelSize.Height * 4 / 1048576d;
            Check(DecodedPageInfo.Size(page) == new ReadingImageSize(4800, 7200)
                && (mode.Name == "height" ? page.PixelSize.Height <= 801 : page.PixelSize.Width == 1280),
                $"Axis-specific {mode.Name} decoding retains original page information and the requested physical resolution");
        }
        Check(axisBytes["width"] > axisBytes["height"] * 4, "A tall page fitted to width intentionally allocates more pixels than fitted to height or window");
        Console.WriteLine($"Zoom pixel sample (4800x7200, 1280x800 physical viewport): height={axisBytes["height"]:F2}MiB; width={axisBytes["width"]:F2}MiB; window={fittedBytes / 1048576d:F2}MiB; original={originalBytes / 1048576d:F2}MiB");
        var pages = Enumerable.Range(0, 6).Select(i =>
        {
            var copy = Path.Combine(area, $"large-{i}.jpg"); File.Copy(path, copy);
            return new ContentItem(ContentLocation.Local(copy), $"large-{i}.jpg", false, new FileInfo(copy).Length);
        }).ToArray();
        using var cache = new ReadingPageCache(decoder);
        cache.Configure(pages, 0, 0, size, 1);
        var first = cache.ReadAsync(pages[0].Location, size, CancellationToken.None); Pump(first); first.Result.Dispose();
        cache.StartPrefetch(); WaitUntil(() => cache.Count == 6);
        var count = cache.DecodeCount;
        timer.Restart(); var next = cache.ReadAsync(pages[1].Location, size, CancellationToken.None); Pump(next); next.Result.Dispose();
        var hitMs = timer.Elapsed.TotalMilliseconds;
        Check(cache.DecodeCount == count && cache.CachedBytes <= 128L * 1024 * 1024,
            "Six large neighbouring pages stay within the cache budget and next-page hits require no decode");
        Console.WriteLine($"Reading cache sample: original={originalMs:F1}ms/{originalBytes / 1048576d:F2}MiB; fitted={fittedMs:F1}ms/{fittedBytes / 1048576d:F2}MiB; cached next={hitMs:F3}ms; six cached={cache.CachedBytes / 1048576d:F2}MiB");
    }

    private static void CheckLargeDecodeCoordination(string fixture)
    {
        var area = Directory.CreateDirectory(Path.Combine(fixture, "large-decode-coordination")).FullName;
        var path = Path.Combine(area, "large-decode.png");
        using (var image = new SkiaSharp.SKBitmap(4096, 4096))
        {
            image.Erase(SkiaSharp.SKColors.LightBlue);
            using var encoded = image.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
            using var output = File.Create(path); encoded.SaveTo(output);
        }
        var sources = new ContentSources(new LocalContentSource());
        var decoder = new ImagePageDecoder(sources); var thumbnails = new ThumbnailService(sources);
        var location = ContentLocation.Local(path);
        var gate = typeof(ImagePageDecoder).Assembly.GetType("LazyCat.Services.ImageReadGate")!.GetMethod("EnterAsync")!;
        var acquire = ((ValueTask<IDisposable?>)gate.Invoke(null, new object[] { CancellationToken.None })!).AsTask();
        Pump(acquire);
        var previewAcquire = ContentWorkScheduler.Shared.EnterAsync(ContentWorkLane.PreviewPixels).AsTask(); Pump(previewAcquire);
        using (acquire.Result)
        using (previewAcquire.Result)
        using (var cancellation = new CancellationTokenSource())
        {
            var reader = decoder.DecodeAsync(location, cancellation.Token, new PageDecodeSize(128, 128));
            var thumb = thumbnails.ReadAsync(new(location, "large-decode.png", false, new FileInfo(path).Length), cancellation.Token, 128);
            Pump(Task.Delay(100));
            Check(!reader.IsCompleted && !thumb.IsCompleted,
                "Reader and thumbnail large-image decodes wait for their own globally bounded lanes");
            cancellation.Cancel();
            var cancelled = false;
            try { Pump(Task.WhenAll(new Task[] { reader, thumb })); }
            catch (OperationCanceledException) { cancelled = true; }
            Check(cancelled && reader.IsCanceled && thumb.IsCanceled,
                "Obsolete large-image requests cancel while waiting without allocating full pixels");
            using var smallCancellation = new CancellationTokenSource();
            var small = decoder.DecodeAsync(ContentLocation.Local(Path.Combine(fixture, "dimensions.bmp")), smallCancellation.Token);
            Pump(Task.Delay(60));
            Check(!small.IsCompleted, "Even small images wait before reading when the shared image pipeline is occupied");
            smallCancellation.Cancel();
            try { Pump(small); throw new Exception("Queued small image ignored cancellation"); }
            catch (OperationCanceledException) { Check(true, "Small image reads can be cancelled before opening their source"); }
        }
        var retry = decoder.DecodeAsync(location, CancellationToken.None, new PageDecodeSize(128, 128)); Pump(retry);
        using (var result = retry.Result)
            Check(result.PixelSize == new PixelSize(128, 128), "Cancelled waits leave the shared gate usable for the next large page");
        var combined = new CombinedCoverSource(path);
        var combinedThumbnails = new ThumbnailService(new ContentSources(combined));
        var archiveItem = new ContentItem(ContentLocation.Local(Path.Combine(area, "combined.zip")), "combined.zip", false, null);
        File.WriteAllBytes(archiveItem.Location.FilePath, Array.Empty<byte>()); // Metadata exists; payload is supplied by the controlled source.
        var hold = ContentWorkScheduler.Shared.EnterAsync(ContentWorkLane.PreviewArchive).AsTask(); Pump(hold);
        using (hold.Result)
        using (var cancellation = new CancellationTokenSource())
        {
            var queued = combinedThumbnails.ReadAsync(archiveItem, cancellation.Token, 128);
            Pump(Task.Delay(50));
            Check(combined.Calls == 0 && !queued.IsCompleted,
                "Combined cover discovery waits for the shared archive permit before opening its source");
            cancellation.Cancel();
            try { Pump(queued); throw new Exception("Combined cover ignored queued cancellation"); }
            catch (OperationCanceledException) { }
            Check(combined.Calls == 0, "Cancelled combined cover requests perform no discovery or source read");
        }
        var combinedRead = combinedThumbnails.ReadAsync(archiveItem, CancellationToken.None, 128); Pump(combinedRead);
        using (var result = combinedRead.Result)
            Check(result?.PixelSize == new PixelSize(128, 128) && combined.Calls == 1 && combined.Reader.Active == 0,
                "Thumbnail decoding uses one combined cover request and disposes its source stream");
        CheckImagePipeline(area);
    }

    private sealed class CombinedCoverSource(string path) : IContentSource, IFolderCoverStreamSource
    {
        public int Calls;
        public RecordingImageSource Reader { get; } = new(path);
        public bool CanHandle(ContentLocation location) => true;
        public ContentLocation? GetParent(ContentLocation location) => null;
        public Task<IReadOnlyList<ContentItem>> ListAsync(ContentLocation location, CancellationToken token, bool directoriesOnly = false)
            => throw new Exception("Combined cover unexpectedly listed its directory");
        public Task<ContentItem?> FindCoverAsync(ContentLocation location, CancellationToken token)
            => throw new Exception("Combined cover unexpectedly performed a separate discovery");
        public Task<Stream> OpenReadAsync(ContentLocation location, CancellationToken token)
            => throw new Exception("Combined cover unexpectedly performed a separate member read");
        public async Task<ContentRead?> OpenCoverAsync(ContentLocation location, CancellationToken token)
        {
            Interlocked.Increment(ref Calls);
            var member = new ContentLocation(location.FilePath, "cover.png");
            return new(new(member, "cover.png", false, null), await Reader.OpenReadAsync(member, token));
        }
    }

    private static void CheckImagePipeline(string area)
    {
        // Test the codec boundary directly: the public reader intentionally turns
        // ordinary I/O failures into visible file placeholders.
        Task<Bitmap> DecodeRaw(IContentSource content, ContentLocation target, CancellationToken token) => Task.Run(async () =>
        {
            using var stream = await content.OpenReadAsync(target, token);
            var method = typeof(ImagePageDecoder).Assembly.GetType("LazyCat.Services.StreamImageDecoder")!.GetMethod("Decode")!;
            try { return (Bitmap)method.Invoke(null, new object?[] { stream, false, default(PageDecodeSize), token, null, 0, target.FilePath })!; }
            catch (TargetInvocationException error) when (error.InnerException is not null)
            { System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error.InnerException).Throw(); throw; }
        });
        var path = Path.Combine(area, "noisy.png");
        using (var pixels = new SkiaSharp.SKBitmap(512, 768))
        {
            var random = new Random(319);
            var row = new byte[pixels.RowBytes];
            for (var y = 0; y < pixels.Height; y++)
            {
                random.NextBytes(row);
                for (var x = 3; x < row.Length; x += 4) row[x] = 255;
                System.Runtime.InteropServices.Marshal.Copy(row, 0, pixels.GetPixels() + y * pixels.RowBytes, row.Length);
            }
            using var encoded = pixels.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
            using var output = File.Create(path); encoded.SaveTo(output);
        }
        var source = new RecordingImageSource(path);
        var sources = new ContentSources(source);
        var location = ContentLocation.Local(path);
        var gate = typeof(ImagePageDecoder).Assembly.GetType("LazyCat.Services.ImageReadGate")!.GetMethod("EnterAsync")!;
        var acquire = ((ValueTask<IDisposable>)gate.Invoke(null, new object[] { CancellationToken.None })!).AsTask(); Pump(acquire);
        var previewAcquire = ContentWorkScheduler.Shared.EnterAsync(ContentWorkLane.PreviewPixels).AsTask(); Pump(previewAcquire);
        var decoder = new ImagePageDecoder(sources);
        using (acquire.Result)
        using (previewAcquire.Result)
        using (var cancellation = new CancellationTokenSource())
        {
            var page = decoder.DecodeAsync(location, cancellation.Token);
            var thumbnail = new ThumbnailService(sources).ReadAsync(new(location, "noisy.png", false, null), cancellation.Token, 128);
            Pump(Task.Delay(80));
            Check(source.Opened == 0, "The shared permit is acquired before reading or ZIP expansion can begin");
            cancellation.Cancel();
            try { Pump(Task.WhenAll(new Task[] { page, thumbnail })); }
            catch (OperationCanceledException) { }
            Check(source.Opened == 0 && page.IsCanceled && thumbnail.IsCanceled,
                "Cancelled queued image requests allocate no source buffers");
        }
        var requests = Enumerable.Range(0, 3).Select(_ => new ImagePageDecoder(sources).DecodeAsync(location, CancellationToken.None)).ToArray();
        Pump(Task.WhenAll(requests));
        try
        {
            Check(source.PeakActive == 1 && source.Active == 0, "Reader instances share one complete read/decode pipeline and dispose each source");
            Check(source.MaxRead <= 64 * 1024, "Native codec reads use bounded chunks rather than full-file pooled arrays");
            using var saved = new MemoryStream(); requests[0].Result.Save(saved); saved.Position = 0;
            using var decoded = SkiaSharp.SKBitmap.Decode(saved);
            using var original = SkiaSharp.SKBitmap.Decode(path);
            Check(decoded.Width == original.Width && decoded.Height == original.Height
                && Enumerable.Range(0, 100).All(i => decoded.GetPixel(i * 5, i * 7) == original.GetPixel(i * 5, i * 7)),
                "Direct stream decoding preserves original PNG pixels and dimensions");
        }
        finally { foreach (var request in requests) request.Result.Dispose(); }
        source.FailReads = true;
        var failure = DecodeRaw(source, location, CancellationToken.None);
        try { Pump(failure); throw new Exception("Native callback lost a stream error"); }
        catch (IOException) { Check(source.Active == 0, "Stream errors return safely from native callbacks and release source ownership"); }
        source.FailReads = false;
        using (var cancellation = new CancellationTokenSource())
        {
            source.BeforeRead = cancellation.Cancel;
            var cancelled = DecodeRaw(source, location, cancellation.Token);
            try { Pump(cancelled); throw new Exception("Native read ignored cancellation"); }
            catch (OperationCanceledException)
            { Check(source.Active == 0, "Cancellation inside a native read callback returns safely and releases the source"); }
            source.BeforeRead = null;
        }
        var retry = decoder.DecodeAsync(location, CancellationToken.None, new PageDecodeSize(128, 128)); Pump(retry);
        using (var bitmap = retry.Result)
            Check(bitmap.PixelSize.Height == 128 && source.Active == 0, "A failed native stream leaves the permit and decoder reusable");

        var jpeg = Path.Combine(area, "small-encoded.jpg");
        using (var pixels = SkiaSharp.SKBitmap.Decode(path))
        using (var encoded = pixels.Encode(SkiaSharp.SKEncodedImageFormat.Jpeg, 85))
        using (var output = File.Create(jpeg)) encoded.SaveTo(output);
        var smallSource = new RecordingImageSource(jpeg);
        var smallDecoder = new ImagePageDecoder(new ContentSources(smallSource));
        var smallLocation = ContentLocation.Local(jpeg);
        // ImageIO uses bounded callbacks throughout; the other backend also has
        // an encoded handoff with larger requests. Both must propagate callback errors.
        var handoffThreshold = OperatingSystem.IsMacOS() ? 256 : 64 * 1024;
        smallSource.BeforeRead = () => { if (smallSource.MaxRead > handoffThreshold) smallSource.FailReads = true; };
        var smallFailure = DecodeRaw(smallSource, smallLocation, CancellationToken.None);
        try { Pump(smallFailure); throw new Exception("Small-source handoff lost a stream error"); }
        catch (IOException)
        { Check(smallSource.MaxRead > handoffThreshold && smallSource.Active == 0, "Small-source native callback I/O failures propagate and release the stream"); }
        smallSource.FailReads = false;
        using (var cancellation = new CancellationTokenSource())
        {
            // Cancel only the encoded handoff, after the bounded header read.
            smallSource.MaxRead = 0;
            smallSource.BeforeRead = () => { if (smallSource.MaxRead > handoffThreshold) cancellation.Cancel(); };
            var smallCancelled = DecodeRaw(smallSource, smallLocation, cancellation.Token);
            try { Pump(smallCancelled); throw new Exception("Small-source handoff ignored cancellation"); }
            catch (OperationCanceledException)
            { Check(smallSource.Active == 0, "The small-source handoff safely releases a cancelled native decode"); }
        }
        smallSource.BeforeRead = null;
        var smallRetry = smallDecoder.DecodeAsync(smallLocation, CancellationToken.None); Pump(smallRetry);
        using (var pixels = smallRetry.Result)
            Check(pixels.PixelSize == new PixelSize(512, 768) && smallSource.Active == 0,
                "The small encoded-source path preserves original dimensions and remains reusable after errors");
    }

    private sealed class RecordingImageSource(string path) : IContentSource
    {
        public int Opened, Active, PeakActive, MaxRead;
        public bool FailReads;
        public Action? BeforeRead;
        public bool CanHandle(ContentLocation location) => true;
        public ContentLocation? GetParent(ContentLocation location) => null;
        public Task<IReadOnlyList<ContentItem>> ListAsync(ContentLocation location, CancellationToken token, bool directoriesOnly = false)
            => Task.FromResult<IReadOnlyList<ContentItem>>(Array.Empty<ContentItem>());
        public Task<Stream> OpenReadAsync(ContentLocation location, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Interlocked.Increment(ref Opened);
            PeakActive = Math.Max(PeakActive, Interlocked.Increment(ref Active));
            return Task.FromResult<Stream>(new RecordedImageStream(this, path));
        }
        private sealed class RecordedImageStream(RecordingImageSource owner, string path) : FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read)
        {
            public override int Read(byte[] buffer, int offset, int count)
            {
                owner.MaxRead = Math.Max(owner.MaxRead, count);
                owner.BeforeRead?.Invoke();
                if (owner.FailReads) throw new IOException("simulated read failure");
                return base.Read(buffer, offset, count);
            }
            protected override void Dispose(bool disposing)
            { if (disposing) Interlocked.Decrement(ref owner.Active); base.Dispose(disposing); }
        }
    }

    private static void CreatePipelineFixture(string area)
    {
        Directory.CreateDirectory(area);
        using (var pixels = new SkiaSharp.SKBitmap(4480, 6720))
        {
            var random = new Random(319);
            var row = new byte[pixels.RowBytes];
            for (var y = 0; y < pixels.Height; y++)
            {
                random.NextBytes(row);
                for (var x = 3; x < row.Length; x += 4) row[x] = 255;
                System.Runtime.InteropServices.Marshal.Copy(row, 0, pixels.GetPixels() + y * pixels.RowBytes, row.Length);
            }
            foreach (var format in new[] { SkiaSharp.SKEncodedImageFormat.Jpeg, SkiaSharp.SKEncodedImageFormat.Png })
            {
                using var encoded = pixels.Encode(format, 85);
                var name = format == SkiaSharp.SKEncodedImageFormat.Jpeg ? "01.jpg" : "02.png";
                using var output = File.Create(Path.Combine(area, name)); encoded.SaveTo(output);
            }
        }
        for (var i = 3; i <= 6; i++) File.Copy(Path.Combine(area, "01.jpg"), Path.Combine(area, $"{i:00}.jpg"), true);
        using var archive = ZipFile.Open(Path.Combine(area, "pages.zip"), ZipArchiveMode.Create);
        foreach (var path in Directory.GetFiles(area).Where(path => FileFormats.CanReadInternally(path)))
            archive.CreateEntryFromFile(path, Path.GetFileName(path), CompressionLevel.NoCompression);
        Console.WriteLine("Created deterministic 4480x6720 JPEG/PNG and ZIP fixture.");
    }

    private static void CheckReadingMemory(string folder, bool fittedOnly, bool fourK = false, bool animation = true, int repeatedOpens = 0)
    {
        var path = Directory.GetFiles(folder).Where(path => FileFormats.CanReadInternally(path)).OrderBy(path => path, StringComparer.Ordinal).First();
        var window = new MainWindow(new RecentFilesStore(Path.Combine(folder, "memory-recent.json")),
            thumbnailSettings: new ThumbnailSettingsStore(Path.Combine(folder, "memory-thumbs.json")))
            { Width = fourK ? 3840 : 1180, Height = fourK ? 2160 : 800,
                ShowInTaskbar = false, Position = new PixelPoint(-20000, -20000) };
        window.Show(); Layout(window, fourK ? 3840 : 1180, fourK ? 2160 : 800);
        typeof(MainWindow).GetField("pageTurnAnimationEnabled", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(window, animation);
        var cache = (ReadingPageCache)typeof(MainWindow).GetField("pageCache", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(window)!;
        var session = (ReadingSession)typeof(MainWindow).GetField("reading", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(window)!;
        var first = window.FindControl<Image>("PageImage")!; var second = window.FindControl<Image>("SecondPageImage")!;
        void Ready()
        {
            WaitUntil(() => first.Source is not null && window.FindControl<TextBlock>("StatusText")!.Text == "阅读中");
            Layout(window, fourK ? 3840 : 1180, fourK ? 2160 : 800); Pump(Task.Delay(60));
        }
        void Sample(string label)
        {
            using var process = Process.GetCurrentProcess(); process.Refresh();
            long Pixels(Image image) => image.Source is Bitmap page ? (long)page.PixelSize.Width * page.PixelSize.Height * 4 : 0;
            Console.WriteLine($"MEMORY {label}: working={process.WorkingSet64 / 1048576d:F1}MiB; private={process.PrivateMemorySize64 / 1048576d:F1}MiB; peakWorking={process.PeakWorkingSet64 / 1048576d:F1}MiB; managed={GC.GetTotalMemory(false) / 1048576d:F1}MiB; cache={cache.CachedBytes / 1048576d:F1}MiB/{cache.Count}; displayed={(Pixels(first) + Pixels(second)) / 1048576d:F1}MiB; skiaCpuCache={SkiaSharp.SKGraphics.GetResourceCacheTotalBytesUsed() / 1048576d:F1}MiB");
        }
        void Click(string name) => window.FindControl<MenuItem>(name)!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        try
        {
            Sample("startup");
            Console.WriteLine($"VIEWPORT client={window.ClientSize}; reader={window.FindControl<Grid>("ReaderArea")!.Bounds.Size}; scaling={window.RenderScaling}");
            Console.WriteLine($"GPU resource budget={new SkiaOptions().MaxGpuResourceSizeBytes} bytes (framework default)");
            Console.WriteLine($"Animation enabled={animation}");
            Pump((Task)typeof(MainWindow).GetMethod("OpenFilePath", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, new object[] { path })!); Ready();
            if (repeatedOpens > 0)
            {
                var archivePath = Directory.GetFiles(folder, "*.zip").FirstOrDefault() ?? path;
                for (var round = 0; round < repeatedOpens; round++)
                {
                    Pump((Task)typeof(MainWindow).GetMethod("OpenFilePath", BindingFlags.NonPublic | BindingFlags.Instance)!
                        .Invoke(window, new object[] { round % 2 == 0 ? path : archivePath })!); Ready();
                    Click("NextPageMenu"); Ready();
                    window.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
                    Pump(Task.Delay(300)); Sample($"repeat return {round + 1}");
                    Check(cache.Count == 0 && cache.CachedBytes == 0 && first.Source is null && second.Source is null,
                        "Repeated ordinary/ZIP reading returns release cache and display ownership");
                }
                Pump(Task.Delay(3000)); Sample("repeat idle");
                return;
            }
            foreach (var mode in fittedOnly ? new[] { "FitMenu", "FitMenu", "FitMenu" } : new[] { "FitMenu", "FitWidthMenu", "ActualSizeMenu", "FitMenu" })
            {
                Click(mode); Ready();
                for (var round = 0; round < 3; round++)
                {
                    for (var i = 0; i < 6; i++)
                    {
                        if (session.Index >= session.Pages.Count - 1)
                            typeof(MainWindow).GetMethod("GoToReadingPage", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, new object[] { 0 });
                        else Click("NextPageMenu");
                        Ready();
                    }
                    Sample($"{mode} round {round + 1}");
                }
            }
            if (fourK && Directory.GetFiles(folder, "*.zip").FirstOrDefault() is { } zip)
            {
                Pump((Task)typeof(MainWindow).GetMethod("OpenFilePath", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, new object[] { zip })!); Ready();
                Click("PageLayoutMenu"); Ready();
                for (var i = 0; i < 10; i++)
                {
                    if (session.SpreadEnd >= session.Pages.Count - 1)
                        typeof(MainWindow).GetMethod("GoToReadingPage", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, new object[] { 0 });
                    else Click("NextPageMenu");
                    Ready(); Sample($"ZIP fitted double {i + 1}");
                }
            }
            if (!fittedOnly)
            {
                Click("ActualSizeMenu"); Ready(); Click("PageLayoutMenu"); Ready(); Sample("original double");
                Click("NextPageMenu"); Ready(); Sample("original double next");
            }
            window.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
            Pump(Task.Delay(600)); Sample("folder after release");
            Check(cache.Count == 0 && cache.CachedBytes == 0 && first.Source is null && second.Source is null,
                "Memory probe releases all reading cache and display ownership on exit");
        }
        finally { window.Close(); }
        Pump(Task.Delay(300)); Sample("closed");
    }

    private static void CheckSpineTurnRendering(string fixture)
    {
        var area = Directory.CreateDirectory(Path.Combine(fixture, "perspective-render")).FullName;
        Bitmap Page(string name, SkiaSharp.SKColor color)
        {
            var path = Path.Combine(area, name + ".png");
            using var pixels = new SkiaSharp.SKBitmap(280, 320); using var canvas = new SkiaSharp.SKCanvas(pixels);
            canvas.Clear(color);
            using var paint = new SkiaSharp.SKPaint { Color = SkiaSharp.SKColors.White, TextSize = 30, IsAntialias = true };
            canvas.DrawText(name, 24, 60, paint);
            for (var y = 100; y < 290; y += 32) canvas.DrawRect(24, y, 150 + y / 8, 10, paint);
            using var data = pixels.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
            using (var output = File.Create(path)) data.SaveTo(output);
            return new Bitmap(path);
        }
        using var oldLeft = Page("OLD 1", SkiaSharp.SKColors.SteelBlue);
        using var oldRight = Page("OLD 2", SkiaSharp.SKColors.DarkGoldenrod);
        using var newLeft = Page("NEW 3", SkiaSharp.SKColors.SeaGreen);
        using var newRight = Page("NEW 4", SkiaSharp.SKColors.IndianRed);
        var canvasControl = new Canvas { Width = 640, Height = 420, Background = new SolidColorBrush(Color.Parse("#707070")) };
        var left = new Image { Source = oldLeft, Width = 280, Height = 320 };
        var right = new Image { Source = oldRight, Width = 280, Height = 320 };
        Canvas.SetLeft(left, 40); Canvas.SetTop(left, 50); Canvas.SetLeft(right, 320); Canvas.SetTop(right, 50);
        canvasControl.Children.Add(left); canvasControl.Children.Add(right);
        var effect = new PageTurnOverlay { Width = 640, Height = 420, IsHitTestVisible = false, TurnsLeft = true,
            CurrentLeft = new PageTurnSurface(oldLeft, new Rect(40, 50, 280, 320), new Rect(oldLeft.Size)),
            CurrentRight = new PageTurnSurface(oldRight, new Rect(320, 50, 280, 320), new Rect(oldRight.Size)),
            IncomingLeft = newLeft, IncomingRight = newRight, IncomingLeftBounds = new Rect(40, 50, 280, 320), IncomingRightBounds = new Rect(320, 50, 280, 320) };
        canvasControl.Children.Add(effect);
        using var owner = new TestWindow(canvasControl);
        owner.Window.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Light;
        Layout(owner.Window, 640, 420);
        var outputDirectory = Path.Combine(Path.GetTempPath(), "LazyCat-perspective-preview"); Directory.CreateDirectory(outputDirectory);
        SkiaSharp.SKBitmap Capture(string name)
        {
            using var render = new RenderTargetBitmap(new PixelSize(640, 420)); render.Render(canvasControl);
            render.Save(Path.Combine(outputDirectory, name + ".png"));
            using var data = new MemoryStream(); render.Save(data); data.Position = 0;
            return SkiaSharp.SKBitmap.Decode(data);
        }
        effect.Progress = 0.5;
        using (var pixels = Capture("waiting"))
            Check(pixels.GetPixel(70, 365).Blue > pixels.GetPixel(70, 365).Red && pixels.GetPixel(570, 365) == SkiaSharp.SKColors.White,
                "A normal unready turn advances over white target paper while retaining the unturned old page");
        effect.Progress = 1;
        using (var pixels = Capture("waiting-complete"))
            Check(pixels.GetPixel(70, 365) == SkiaSharp.SKColors.White && pixels.GetPixel(570, 365) == SkiaSharp.SKColors.White,
                "A completed slow turn covers both old pages with white paper");
        effect.UseCurrentImageForPreview = false; effect.Progress = 0.25;
        using (var pixels = Capture("rapid-paper-front"))
            Check(pixels.GetPixel(420, 350).Red == pixels.GetPixel(420, 350).Green && pixels.GetPixel(420, 350).Red > 150
                && pixels.GetPixel(570, 350) == SkiaSharp.SKColors.White,
                "Rapid preview uses shaded white paper without displaying staged target textures");
        owner.Window.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Dark;
        Layout(owner.Window, 640, 420);
        var darkPaper = SkiaSharp.SKColor.Parse(ReadingPaperColors.DarkDefault);
        using (var pixels = Capture("rapid-paper-front-dark"))
            Check(pixels.GetPixel(570, 350) == darkPaper && pixels.GetPixel(420, 350).Red < darkPaper.Red,
                "Switching to dark mode during a rapid preview recolors the blank sheet and the shaded turning face");
        effect.Progress = 1;
        using (var pixels = Capture("waiting-complete-dark"))
            Check(pixels.GetPixel(70, 365) == darkPaper && pixels.GetPixel(570, 365) == darkPaper,
                "A completed dark turn keeps both blank target sheets dark while decoding finishes");
        owner.Window.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Light;
        Layout(owner.Window, 640, 420);
        effect.UseCurrentImageForPreview = true;
        effect.ContentReady = true; effect.Progress = 0;
        using (var pixels = Capture("start"))
            Check(pixels.GetPixel(290, 365).Blue > pixels.GetPixel(290, 365).Red && pixels.GetPixel(350, 365).Blue < 40,
                "The perspective turn starts over the unchanged current pair");
        effect.Progress = 0.25;
        using (var pixels = Capture("left-front"))
        {
            Check(pixels.GetPixel(70, 365).Blue > pixels.GetPixel(70, 365).Red
                && pixels.GetPixel(570, 365).Red > pixels.GetPixel(570, 365).Green * 2,
                "Left turning keeps page 1 on the left and reveals page 4 underneath on the right");
            Check(pixels.GetPixel(420, 350).Blue < 40 && pixels.GetPixel(420, 350).Red > pixels.GetPixel(420, 350).Green,
                "The front of the left-turning perspective leaf is the actual old page 2");
        }
        effect.Progress = 0.5;
        using (var pixels = Capture("left-spine"))
            Check(pixels.GetPixel(70, 365).Blue > pixels.GetPixel(70, 365).Red
                && pixels.GetPixel(570, 365).Red > pixels.GetPixel(570, 365).Green * 2,
                "At the edge-on midpoint the static visible pair is exactly page 1 and page 4");
        effect.Progress = 0.75;
        using (var pixels = Capture("left-back"))
            Check(pixels.GetPixel(110, 350).Green > pixels.GetPixel(110, 350).Red * 2
                && pixels.GetPixel(570, 350).Red > pixels.GetPixel(570, 350).Green * 2,
                "The reverse is actual page 3 falling over page 1 while page 4 remains stationary");
        for (var frame = 0; frame <= 20; frame++)
        { effect.Progress = frame / 20d; using var pixels = Capture($"left-{frame:00}"); }
        effect.TurnsLeft = false; effect.Progress = 0.25;
        using (var pixels = Capture("right-front"))
            Check(pixels.GetPixel(70, 365).Green > pixels.GetPixel(70, 365).Red * 2 && pixels.GetPixel(570, 365).Blue < 40
                && pixels.GetPixel(200, 350).Blue > pixels.GetPixel(200, 350).Red,
                "Right turning mirrors the composition: page 3 beneath old page 1, with page 2 stationary on the right");
        effect.Progress = 0.75;
        using (var pixels = Capture("right-back"))
            Check(pixels.GetPixel(500, 350).Red > pixels.GetPixel(500, 350).Green * 2 && pixels.GetPixel(70, 350).Green > pixels.GetPixel(70, 350).Red * 2,
                "The right-turning reverse carries page 4 while page 3 stays underneath on the left");
        for (var frame = 0; frame <= 20; frame++)
        { effect.Progress = frame / 20d; using var pixels = Capture($"right-{frame:00}"); }
        effect.Progress = 1;
        using (var pixels = Capture("complete"))
            Check(pixels.GetPixel(70, 365).Green > pixels.GetPixel(70, 365).Red * 2
                && pixels.GetPixel(570, 365).Red > pixels.GetPixel(570, 365).Green * 2,
                "Both directions finish at the exact target page 3 and page 4 positions");
        Bitmap Joined(string name, string a, string b)
        {
            using var pixels = new SkiaSharp.SKBitmap(560, 320); using var canvas = new SkiaSharp.SKCanvas(pixels);
            using var l = SkiaSharp.SKBitmap.Decode(Path.Combine(area, a + ".png")); using var r = SkiaSharp.SKBitmap.Decode(Path.Combine(area, b + ".png"));
            canvas.DrawBitmap(l, 0, 0); canvas.DrawBitmap(r, 280, 0);
            var path = Path.Combine(area, name + ".png"); using var data = pixels.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
            using (var output = File.Create(path)) data.SaveTo(output); return new Bitmap(path);
        }
        using var oldSingle = Joined("old-single", "OLD 1", "OLD 2");
        using var newSingle = Joined("new-single", "NEW 3", "NEW 4");
        effect.CurrentRight = null; effect.CurrentLeft = new(oldSingle, new Rect(40, 50, 560, 320), new Rect(oldSingle.Size));
        effect.IncomingRight = null; effect.IncomingLeft = newSingle; effect.IncomingLeftBounds = new Rect(40, 50, 560, 320);
        foreach (var turnsLeft in new[] { true, false })
        {
            effect.TurnsLeft = turnsLeft; effect.Progress = 0.25;
            using var pixels = Capture(turnsLeft ? "single-outgoing" : "single-returning");
            Check(pixels.GetPixel(70, 365).Blue > pixels.GetPixel(70, 365).Red
                && (turnsLeft ? pixels.GetPixel(570, 365).Red > pixels.GetPixel(570, 365).Green * 2
                    : pixels.GetPixel(570, 365).Blue < 40 && pixels.GetPixel(570, 365).Red > pixels.GetPixel(570, 365).Green),
                turnsLeft ? "Forward single-page turning lifts the old leaf over the prepared target from the left spine"
                    : "Backward single-page turning keeps the current page beneath the incoming leaf at the left spine");
            effect.Progress = 0.75;
            using var later = Capture(turnsLeft ? "single-outgoing-late" : "single-returning-late");
            Check(later.GetPixel(70, 365).Green > later.GetPixel(70, 365).Red * 2
                && (turnsLeft ? later.GetPixel(570, 365).Red > later.GetPixel(570, 365).Green * 2
                    : later.GetPixel(570, 365).Blue < 40 && later.GetPixel(570, 365).Red > later.GetPixel(570, 365).Green),
                turnsLeft ? "Forward turning reveals the complete target after the leaf passes the left spine"
                    : "Backward turning lowers the target leaf from the left spine while the current page remains at the free edge");
            effect.Progress = 1;
            using var end = Capture(turnsLeft ? "single-outgoing-end" : "single-returning-end");
            Check(end.GetPixel(70, 365).Green > end.GetPixel(70, 365).Red * 2
                && end.GetPixel(570, 365).Red > end.GetPixel(570, 365).Green * 2,
                "Both single-page directions finish on the complete target without mirrored text or stale edges");
        }
        effect.CurrentLeft = new(oldLeft, new Rect(40, 50, 280, 320), new Rect(oldLeft.Size));
        effect.CurrentRight = new(oldRight, new Rect(320, 50, 280, 320), new Rect(oldRight.Size));
        effect.TurnsLeft = true; effect.Progress = 0.75;
        using (var pixels = Capture("odd-back"))
            Check(pixels.GetPixel(110, 350).Green > pixels.GetPixel(110, 350).Red * 2
                && pixels.GetPixel(570, 350).Red > pixels.GetPixel(570, 350).Green * 2,
                "An odd target page is cropped into matching static and reverse regions without squeezing the full picture");
        effect.IncomingLeftBounds = new Rect(180, 130, 280, 160); effect.Progress = 1;
        using (var pixels = Capture("new-aspect-complete"))
            Check(pixels.GetPixel(70, 210) == new SkiaSharp.SKColor(112, 112, 112)
                && pixels.GetPixel(200, 210).Green > pixels.GetPixel(200, 210).Red * 2 && pixels.GetPixel(440, 210).Red > pixels.GetPixel(440, 210).Green * 2,
                "The final frame for a changed aspect ratio removes all old margins before source commit");
        effect.ClearImages();
        using (var pixels = Capture("cancelled"))
            Check(effect.CurrentLeft.Image is null && effect.CurrentRight is null && effect.IncomingLeft is null && effect.IncomingRight is null && !effect.ContentReady
                && pixels.GetPixel(70, 365).Blue > pixels.GetPixel(70, 365).Red,
                "Cancelling clears every borrowed current and target reference and reveals the retained original pair");
    }
    private static void CheckPageTurnAnimation(string fixture)
    {
        var area = Directory.CreateDirectory(Path.Combine(fixture, "page-turn-animation")).FullName;
        for (var i = 0; i < 8; i++)
        {
            using var image = new SkiaSharp.SKBitmap(240, 360);
            using var canvas = new SkiaSharp.SKCanvas(image); canvas.Clear(SkiaSharp.SKColors.LightSteelBlue);
            using var paint = new SkiaSharp.SKPaint { Color = i % 2 == 0 ? SkiaSharp.SKColors.SteelBlue : SkiaSharp.SKColors.DarkGoldenrod };
            for (var y = 50; y < 350; y += 30) canvas.DrawRect(20, y, 200, 12, paint);
            using var encoded = image.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
            using var output = File.Create(Path.Combine(area, $"page{i}.png")); encoded.SaveTo(output);
        }
        var decoder = new ControlledSpreadDecoder();
        var window = new MainWindow(new RecentFilesStore(Path.Combine(area, "recent.json")), pageDecoder: decoder,
            thumbnailSettings: new ThumbnailSettingsStore(Path.Combine(area, "thumb.json")))
            { ShowInTaskbar = false, Opacity = 0, Position = new PixelPoint(-20000, -20000) };
        typeof(MainWindow).GetField("pageTurnAnimationEnabled", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(window, true);
        window.Show();
        try
        {
            var open = typeof(MainWindow).GetMethod("OpenFilePath", BindingFlags.NonPublic | BindingFlags.Instance)!;
            var session = (ReadingSession)typeof(MainWindow).GetField("reading", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(window)!;
            var first = window.FindControl<Image>("PageImage")!;
            var second = window.FindControl<Image>("SecondPageImage")!;
            var effect = window.FindControl<PageTurnOverlay>("PageTurnEffect")!;
            var loading = window.FindControl<Border>("ReadingLoadingIndicator")!;
            void Click(string name) => window.FindControl<MenuItem>(name)!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            void Complete(int i) => decoder.Requests[i].Completion.SetResult(new Bitmap(decoder.Requests[i].Location.FilePath));
            bool Ready() => window.FindControl<TextBlock>("StatusText")!.Text == "阅读中" && !effect.IsVisible && !loading.IsVisible;
            Pump((Task)open.Invoke(window, new object[] { Path.Combine(area, "page0.png") })!);
            WaitUntil(() => decoder.Requests.Count == 1); Complete(0); WaitUntil(Ready); Layout(window);
            for (var page = 0; page < session.Pages.Count; page += 2)
                Pump(session.MixedLayout!.ResolveAsync(page, 1, (_, _) => Task.FromResult(ReadingPageKind.Portrait), CancellationToken.None));
            var old = first.Source;
            Click("NextPageMenu"); Click("NextPageMenu"); Click("NextPageMenu");
            Check(session.Index == 3 && effect.IsVisible && effect.TurnsLeft && !effect.IsHitTestVisible,
                "Rapid forward inputs update the final target and immediately show the perspective preview");
            Check(decoder.Requests.Count == 2 && decoder.Requests[1].Token.IsCancellationRequested && ReferenceEquals(first.Source, old),
                "The first ordinary target starts immediately, then rapid input cancels it without decoding further intermediate pages");
            WaitUntil(() => effect.Progress > 0.05);
            Check(decoder.Requests.Count == 2 && !loading.IsVisible, "The animation advances before the final target enters decoding and shows the hint only after completion");
            Layout(window);
            using (var screenshot = new RenderTargetBitmap(new PixelSize((int)window.ClientSize.Width, (int)window.ClientSize.Height)))
            { screenshot.Render((Control)window.Content!); screenshot.Save(Path.Combine(Path.GetTempPath(), "LazyCat-page-turn-preview.png")); }
            WaitUntil(() => decoder.Requests.Count == 3);
            Check(decoder.Requests[2].Location.FilePath.EndsWith("page3.png", StringComparison.Ordinal)
                && ReferenceEquals(first.Source, old), "Only the final rapid-turn target enters the decoder while the old page remains visible");
            Complete(1); Pump(Task.Delay(30));
            Check(ReferenceEquals(first.Source, old), "The cancelled initial decode cannot replace the displayed image or its page number");
            Complete(2);
            WaitUntil(Ready);
            Check(!effect.IsVisible && effect.CurrentLeft.Image is null && effect.CurrentRight is null && effect.IncomingLeft is null && effect.IncomingRight is null
                && !loading.IsVisible && !ReferenceEquals(first.Source, old),
                "A ready target replaces the old page after the fold and releases the animation's borrowed source");
            old = first.Source; Click("NextPageMenu"); WaitUntil(() => decoder.Requests.Count == 4);
            WaitUntil(() => effect.IsVisible && !effect.ContentReady && loading.IsVisible);
            Check(ReferenceEquals(first.Source, old) && window.FindControl<TextBlock>("ReadingLoadingText")!.Text!.Contains("5"),
                "A slow target keeps ownership of the old image while its white waiting sheet names the pending page");
            var held = effect.Progress; Pump(Task.Delay(70));
            Check(held == 1 && effect.Progress == 1 && !effect.ContentReady && effect.IncomingLeft is null,
                "A single slow turn waits at its completed white sheet without replaying");
            Complete(3); WaitUntil(Ready);
            Click("PreviousPageMenu");
            Check(effect.IsVisible && session.Index == 3 && !effect.TurnsLeft,
                "Backward navigation prepares the previous page and reverses the perspective turn");
            Click("ReadingDirectionMenu");
            Check(!session.RightToLeft, "A pending turn defers changes to the reading direction");
            WaitUntil(() => decoder.Requests.Count == 5); Complete(4); WaitUntil(Ready);
            Click("ReadingDirectionMenu"); WaitUntil(() => decoder.Requests.Count == 6); Complete(5); WaitUntil(Ready);
            window.FindControl<Grid>("ReaderArea")!.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Left });
            Check(session.Index == 4 && effect.IsVisible && !effect.TurnsLeft,
                "Right-to-left navigation reverses the physical turn while keeping its page mapping");
            window.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
            Check(effect.IsVisible, "Ordinary return does not interrupt an accepted image turn");
            typeof(MainWindow).GetMethod("CancelPageLoad", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, null);
            typeof(MainWindow).GetMethod("ShowFolderView", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, null);
            Complete(6);
            Pump(Task.Delay(150));
            Check(decoder.Requests.Count == 7 && !effect.IsVisible && effect.IncomingLeft is null && !loading.IsVisible,
                "Leaving cancels the ordinary target and rejects its late result without retaining animation images");
            Pump((Task)open.Invoke(window, new object[] { Path.Combine(area, "page0.png") })!);
            WaitUntil(() => decoder.Requests.Count == 8); Complete(7); WaitUntil(Ready);
            for (var page = 0; page < session.Pages.Count; page += 2)
                Pump(session.MixedLayout!.ResolveAsync(page, 1, (_, _) => Task.FromResult(ReadingPageKind.Portrait), CancellationToken.None));
            Click("PageLayoutMenu"); WaitUntil(() => decoder.Requests.Count == 9); Complete(8);
            WaitUntil(() => decoder.Requests.Count == 10); Complete(9); WaitUntil(Ready);
            var burstStart = decoder.Requests.Count;
            Click("NextPageMenu"); Click("NextPageMenu");
            Check(session.Index == 4 && effect.IsVisible, "Rapid double-page input immediately targets the final complete group");
            WaitUntil(() => decoder.Requests.Skip(burstStart).Any(request => !request.Token.IsCancellationRequested
                && request.Location.FilePath.EndsWith("page4.png", StringComparison.Ordinal)));
            foreach (var request in decoder.Requests.Skip(burstStart).Where(request => request.Token.IsCancellationRequested))
                if (!request.Completion.Task.IsCompleted) request.Completion.SetResult(new Bitmap(request.Location.FilePath));
            var finalFirst = Array.FindIndex(decoder.Requests.ToArray(), burstStart, request => !request.Token.IsCancellationRequested
                && request.Location.FilePath.EndsWith("page4.png", StringComparison.Ordinal));
            Complete(finalFirst);
            WaitUntil(() => decoder.Requests.Skip(burstStart).Any(request => !request.Token.IsCancellationRequested
                && request.Location.FilePath.EndsWith("page5.png", StringComparison.Ordinal)));
            Complete(Array.FindIndex(decoder.Requests.ToArray(), burstStart, request => !request.Token.IsCancellationRequested
                && request.Location.FilePath.EndsWith("page5.png", StringComparison.Ordinal))); WaitUntil(Ready);
            Check(second.IsVisible && window.FindControl<TextBlock>("PageNumberText")!.Text == "页码：5–6 / 8"
                && decoder.Requests.Skip(burstStart).All(request => !request.Location.FilePath.EndsWith("page3.png", StringComparison.Ordinal)),
                "The final double-page target commits as a complete pair after its animation");
            var beforeJump = decoder.Requests.Count;
            var jump = window.FindControl<TextBox>("PageJumpInput")!; jump.Text = "8";
            window.FindControl<Button>("PageJumpButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            WaitUntil(() => decoder.Requests.Count > beforeJump);
            window.Close();
            Check(!window.IsVisible && decoder.Requests[beforeJump].Token.IsCancellationRequested,
                "Ordinary close cancels an animated spread without waiting for its decoder");
            Complete(beforeJump); Pump(Task.Delay(40));
            Check(!effect.IsVisible && effect.CurrentLeft.Image is null && effect.CurrentRight is null && effect.IncomingLeft is null
                && first.Source is null && second.Source is null,
                "Closing during a pending animated spread clears current and target references and rejects late results");
        }
        finally { window.Close(); }
        var coldDecoder = new ControlledSpreadDecoder();
        var cold = new MainWindow(new RecentFilesStore(Path.Combine(area, "cold-recent.json")), pageDecoder: coldDecoder)
            { ShowInTaskbar = false, Opacity = 0, Position = new PixelPoint(-20000, -20000) };
        typeof(MainWindow).GetField("pageTurnAnimationEnabled", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(cold, true);
        cold.Show();
        try
        {
            var open = typeof(MainWindow).GetMethod("OpenFilePath", BindingFlags.NonPublic | BindingFlags.Instance)!;
            Pump((Task)open.Invoke(cold, new object[] { Path.Combine(area, "page0.png") })!); Layout(cold);
            var effect = cold.FindControl<PageTurnOverlay>("PageTurnEffect")!;
            cold.FindControl<MenuItem>("NextPageMenu")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Check(effect.IsVisible && !effect.ContentReady,
                "Turning before the first image loads immediately starts a paper preview");
            Pump(Task.Delay(50));
            cold.FindControl<MenuItem>("NextPageMenu")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Check(effect.Progress < 0.02, "Repeated same-direction input immediately starts its own paper preview without queued playback");
            cold.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
            Check(effect.IsVisible, "Ordinary return cannot interrupt accepted cold-start turns");
            typeof(MainWindow).GetMethod("CancelPageLoad", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(cold, null);
            typeof(MainWindow).GetMethod("ShowFolderView", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(cold, null);
            coldDecoder.Requests[0].Completion.SetResult(new Bitmap(coldDecoder.Requests[0].Location.FilePath));
            Pump(Task.Delay(150));
            Check(coldDecoder.Requests.Count == 1 && !effect.IsVisible,
                "Cancelling cold rapid navigation prevents both intermediate and abandoned final decodes");
        }
        finally { cold.Close(); }
    }

    private static void CheckAtomicSpreadDisplay(string fixture)
    {
        var area = Directory.CreateDirectory(Path.Combine(fixture, "atomic-spread")).FullName;
        for (var i = 1; i <= 5; i++) File.Copy(Path.Combine(fixture, "dimensions.bmp"), Path.Combine(area, $"{i}.bmp"));
        var decoder = new ControlledSpreadDecoder();
        var window = new MainWindow(new RecentFilesStore(Path.Combine(area, "recent.json")), pageDecoder: decoder,
            thumbnailSettings: new ThumbnailSettingsStore(Path.Combine(area, "thumb.json")))
            { ShowInTaskbar = false, Opacity = 0, Position = new PixelPoint(-20000, -20000) };
        window.Show();
        try
        {
            var open = typeof(MainWindow).GetMethod("OpenFilePath", BindingFlags.NonPublic | BindingFlags.Instance)!;
            var first = window.FindControl<Image>("PageImage")!;
            var second = window.FindControl<Image>("SecondPageImage")!;
            void Click(string name) => window.FindControl<MenuItem>(name)!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            void Complete(int index) => decoder.Requests[index].Completion.SetResult(new Bitmap(decoder.Requests[index].Location.FilePath));
            Pump((Task)open.Invoke(window, new object[] { Path.Combine(area, "1.bmp") })!);
            WaitUntil(() => decoder.Requests.Count == 1); Complete(0); WaitUntil(() => first.Source is not null); Layout(window);
            var session = (ReadingSession)typeof(MainWindow).GetField("reading", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(window)!;
            for (var page = 0; page < session.Pages.Count; page += 2)
                Pump(session.MixedLayout!.ResolveAsync(page, 1, (_, _) => Task.FromResult(ReadingPageKind.Portrait), CancellationToken.None));
            var single = first.Source; var singleWidth = first.Width;
            Click("PageLayoutMenu"); WaitUntil(() => decoder.Requests.Count == 2);
            Complete(1); WaitUntil(() => decoder.Requests.Count == 3); Layout(window);
            Check(ReferenceEquals(first.Source, single) && !second.IsVisible && first.Width == singleWidth,
                "Enabling double-page mode retains the previous single page until both new pages are ready");
            Complete(2); WaitUntil(() => second.Source is not null); Layout(window);
            Check(!ReferenceEquals(first.Source, single) && first.Source is not null && second.IsVisible,
                "Both prepared page sources become visible together when the partner finishes");
            var oldFirst = first.Source; var oldSecond = second.Source;
            var oldFirstWidth = first.Width; var oldSecondWidth = second.Width;
            Click("NextPageMenu"); WaitUntil(() => decoder.Requests.Count == 4);
            Complete(3); WaitUntil(() => decoder.Requests.Count == 5); Layout(window);
            Check(ReferenceEquals(first.Source, oldFirst) && ReferenceEquals(second.Source, oldSecond)
                && first.Width == oldFirstWidth && second.Width == oldSecondWidth,
                "A slow second page cannot publish half a spread or resize the retained previous pair");
            Check(window.FindControl<TextBlock>("StatusText")!.Text == "正在加载内容…",
                "The retained previous spread is accompanied by an explicit loading status");
            WaitUntil(() => window.FindControl<Border>("ReadingLoadingIndicator")!.IsVisible);
            Check(window.FindControl<Border>("ReadingLoadingIndicator")!.IsVisible
                && window.FindControl<TextBlock>("ReadingLoadingText")!.Text!.Contains("3–4"),
                "Pending page ranges are visible on the reading canvas while a slow partner loads");
            // Skip to the odd final page while the old partner deliberately ignores cancellation.
            Click("NextPageMenu"); WaitUntil(() => decoder.Requests.Count == 6); Complete(5);
            WaitUntil(() => !second.IsVisible && !ReferenceEquals(first.Source, oldFirst));
            var last = first.Source;
            Complete(4); Pump(Task.Delay(30)); Layout(window);
            Check(ReferenceEquals(first.Source, last) && second.Source is null && !second.IsVisible,
                "A cancelled late partner cannot overwrite the newer odd final page");
            Check(!window.FindControl<Border>("ReadingLoadingIndicator")!.IsVisible,
                "The canvas loading indicator clears when the final current request completes");
            Click("PreviousPageMenu"); WaitUntil(() => decoder.Requests.Count == 7); Complete(6);
            WaitUntil(() => decoder.Requests.Count == 8);
            window.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
            Check(!window.FindControl<FileGrid>("FileList")!.IsVisible, "Ordinary return rejects a pending spread replacement");
            typeof(MainWindow).GetMethod("CancelPageLoad", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, null);
            typeof(MainWindow).GetMethod("ShowFolderView", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, null);
            Complete(7); Pump(Task.Delay(30));
            Check(window.FindControl<FileGrid>("FileList")!.IsVisible && first.Source is null && second.Source is null,
                "Returning to the directory disposes the staged pair and rejects its late completion");
        }
        finally { window.Close(); }
    }

    private static void CheckPacedRapidTurns(string fixture)
    {
        var area = Directory.CreateDirectory(Path.Combine(fixture, "paced-rapid-turns")).FullName;
        for (var i = 0; i < 8; i++)
            File.Copy(Path.Combine(fixture, "page-turn-animation", $"page{i}.png"), Path.Combine(area, $"page{i}.png"));
        var decoder = new ControlledSpreadDecoder();
        var window = new MainWindow(new RecentFilesStore(Path.Combine(area, "recent.json")), pageDecoder: decoder,
            thumbnailSettings: new ThumbnailSettingsStore(Path.Combine(area, "thumb.json")))
            { ShowInTaskbar = false, Opacity = 0, Position = new PixelPoint(-20000, -20000) };
        window.Show();
        try
        {
            var first = window.FindControl<Image>("PageImage")!;
            var effect = window.FindControl<PageTurnOverlay>("PageTurnEffect")!;
            var loading = window.FindControl<Border>("ReadingLoadingIndicator")!;
            void Click() => window.FindControl<MenuItem>("NextPageMenu")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Pump((Task)typeof(MainWindow).GetMethod("OpenFilePath", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window,
                new object[] { Path.Combine(area, "page0.png") })!);
            WaitUntil(() => decoder.Requests.Count == 1);
            decoder.Requests[0].Completion.SetResult(new Bitmap(decoder.Requests[0].Location.FilePath));
            WaitUntil(() => window.FindControl<TextBlock>("StatusText")!.Text == "阅读中"); Layout(window);
            var old = first.Source;
            var previewPhases = new List<double>();
            for (var i = 0; i < 4; i++)
            {
                Click(); Pump(Task.Delay(180));
                previewPhases.Add(effect.Progress);
                Check(decoder.Requests.Count == 2 && ReferenceEquals(first.Source, old) && effect.IsVisible
                    && loading.IsVisible == (effect.Progress >= 1),
                    $"Paced rapid input {i + 1} keeps its preview without intermediate decoding (reads={decoder.Requests.Count}, visible={effect.IsVisible}, loading={loading.IsVisible}, phase={effect.Progress:F3})");
            }
            Check(previewPhases.All(phase => phase > 0 && phase < 1) && !effect.UseCurrentImageForPreview && !effect.ContentReady,
                "Rapid navigation advances only for fresh input while the final target is still unavailable");
            decoder.Requests[1].Completion.SetResult(new Bitmap(decoder.Requests[1].Location.FilePath));
            WaitUntil(() => decoder.Requests.Count == 3);
            Check(decoder.Requests[2].Location.FilePath.EndsWith("page4.png", StringComparison.Ordinal),
                "Only the last page starts decoding after the entire paced input burst becomes quiet");
            Pump(Task.Delay(500));
            Check(effect.IsVisible && loading.IsVisible && !effect.ContentReady && ReferenceEquals(first.Source, old),
                "A slow final decode retains the old image ownership beneath its stationary white sheet");
            WaitUntil(() => effect.Progress >= 1);
            var reader = window.FindControl<Grid>("ReaderArea")!;
            using (var render = new RenderTargetBitmap(new PixelSize((int)reader.Bounds.Width, (int)reader.Bounds.Height)))
            {
                render.Render(reader); render.Save(Path.Combine(Path.GetTempPath(), "LazyCat-rapid-background.png"));
                using var bytes = new MemoryStream(); render.Save(bytes); bytes.Position = 0;
                using var pixels = SkiaSharp.SKBitmap.Decode(bytes);
                var pixel = pixels.GetPixel(pixels.Width / 2, pixels.Height * 3 / 4);
                Check(pixel.Red == pixel.Green && pixel.Green == pixel.Blue,
                    "The rapid preview canvas shows neutral paper rather than replaying the old blue picture");
            }
            Check(effect.Progress == 1 && ReferenceEquals(first.Source, old),
                "A quiet burst holds its completed paper instead of starting another automatic turn");
            decoder.Requests[2].Completion.SetResult(new Bitmap(decoder.Requests[2].Location.FilePath));
            WaitUntil(() => window.FindControl<TextBlock>("StatusText")!.Text == "阅读中");
            Check(!effect.IsVisible && ReferenceEquals(first.Source, decoder.Requests[2].Completion.Task.Result),
                "A slow final picture replaces the white paper after both loading and animation finish");
            WaitUntil(() => window.FindControl<TextBlock>("StatusText")!.Text == "阅读中");
            Check(decoder.Requests.Count == 3 && !ReferenceEquals(first.Source, old) && !effect.IsVisible,
                "The quiet burst commits its final target and clears the preview without decoding skipped pages");
            Click(); Pump(Task.Delay(160)); Click(); Pump(Task.Delay(80));
            window.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
            Check(effect.IsVisible, "Ordinary return is rejected throughout a paced rapid input queue");
            typeof(MainWindow).GetMethod("CancelPageLoad", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, null);
            typeof(MainWindow).GetMethod("ShowFolderView", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, null);
            decoder.Requests[3].Completion.SetResult(new Bitmap(decoder.Requests[3].Location.FilePath));
            Pump(Task.Delay(350));
            Check(decoder.Requests.Count == 4 && !effect.IsVisible && effect.IncomingLeft is null,
                "Exiting during a paced rapid burst prevents its abandoned final target from loading");
        }
        finally { window.Close(); }
    }

    private static void CheckIntermediateTurnCadence(string fixture)
    {
        var area = Directory.CreateDirectory(Path.Combine(fixture, "intermediate-turns")).FullName;
        for (var i = 0; i < 8; i++)
        {
            using var pixels = new SkiaSharp.SKBitmap(80, 100);
            pixels.Erase(new SkiaSharp.SKColor((byte)(20 + i * 25), 80, 160));
            using var encoded = pixels.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
            using var output = File.Create(Path.Combine(area, $"{i}.png")); encoded.SaveTo(output);
        }
        var flags = BindingFlags.Instance | BindingFlags.NonPublic;
        foreach (var interval in new[] { 180, 260, 330, 360, 390 })
        {
            var window = new MainWindow(new RecentFilesStore(Path.Combine(area, $"recent-{interval}.json")))
                { ShowInTaskbar = false, Opacity = 0, Position = new PixelPoint(-20000, -20000) };
            window.Show();
            try
            {
                Pump((Task)typeof(MainWindow).GetMethod("OpenFilePath", flags)!.Invoke(window, new object[] { Path.Combine(area, "0.png") })!);
                var cache = (ReadingPageCache)typeof(MainWindow).GetField("pageCache", flags)!.GetValue(window)!;
                var session = (ReadingSession)typeof(MainWindow).GetField("reading", flags)!.GetValue(window)!;
                var effect = window.FindControl<PageTurnOverlay>("PageTurnEffect")!;
                var image = window.FindControl<Image>("PageImage")!;
                Layout(window);
                WaitUntil(() => window.FindControl<TextBlock>("StatusText")!.Text == "阅读中");
                var size = (PageDecodeSize)typeof(MainWindow).GetMethod("GetPageDecodeSize", flags)!.Invoke(window, null)!;
                WarmReadingCache(cache, session.Pages.Take(3), size);
                void PressNext() => window.FindControl<Grid>("ReaderArea")!.RaiseEvent(new KeyEventArgs
                    { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Right });
                PressNext(); Pump(Task.Delay(interval));
                var previous = effect.Progress;
                var pending = effect.IsVisible;
                Check(previous is >= 0 and <= 1 && (!pending || effect.ContentReady),
                    $"The cached turn exposes a valid completion state before the {interval} ms key press");
                PressNext();
                Check(session.Index == 2 && effect.IsVisible && effect.UseCurrentImageForPreview == !pending && effect.Progress < 0.02,
                    $"A {interval} ms key press merges only an unfinished turn and starts normally after completion");
                WaitUntil(() => !effect.IsVisible && !window.FindControl<Border>("ReadingLoadingIndicator")!.IsVisible);
                using var encoded = new MemoryStream(); ((Bitmap)image.Source!).Save(encoded); encoded.Position = 0;
                using var shown = SkiaSharp.SKBitmap.Decode(encoded);
                Check(session.Index == 2 && shown.GetPixel(0, 0).Red == 70 && effect.CurrentLeft.Image is null && effect.IncomingLeft is null,
                    $"Intermediate {interval} ms input displays its final page and releases borrowed animation images");
            }
            finally { window.Close(); Dispatcher.UIThread.RunJobs(); }
        }
    }

    private static void CheckSingleInputTurn(string fixture)
    {
        var area = Directory.CreateDirectory(Path.Combine(fixture, "single-input-cycle")).FullName;
        for (var i = 0; i < 16; i++) File.Copy(Path.Combine(fixture, "page-turn-animation", $"page{i % 8}.png"), Path.Combine(area, $"page{i}.png"));
        var decoder = new ControlledSpreadDecoder();
        var window = new MainWindow(new RecentFilesStore(Path.Combine(area, "recent.json")), pageDecoder: decoder,
            thumbnailSettings: new ThumbnailSettingsStore(Path.Combine(area, "thumb.json")))
            { ShowInTaskbar = false, Opacity = 0, Position = new PixelPoint(-20000, -20000) };
        window.Show();
        try
        {
            var reader = window.FindControl<Grid>("ReaderArea")!;
            var effect = window.FindControl<PageTurnOverlay>("PageTurnEffect")!;
            var first = window.FindControl<Image>("PageImage")!;
            var session = (ReadingSession)typeof(MainWindow).GetField("reading", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(window)!;
            bool Ready() => window.FindControl<TextBlock>("StatusText")!.Text == "阅读中";
            void Complete(int index) => decoder.Requests[index].Completion.SetResult(new Bitmap(decoder.Requests[index].Location.FilePath));
            Pump((Task)typeof(MainWindow).GetMethod("OpenFilePath", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window,
                new object[] { Path.Combine(area, "page0.png") })!);
            WaitUntil(() => decoder.Requests.Count == 1); Complete(0); WaitUntil(Ready); Layout(window);
            var expectedPage = 0;
            void Navigate(string input)
            {
                if (input == "mouse")
                {
                    var pointer = new Avalonia.Input.Pointer(98, PointerType.Mouse, true);
                    var point = reader.TranslatePoint(new Point(30, 30), window)!.Value;
                    reader.RaiseEvent(new PointerPressedEventArgs(reader, pointer, window, point, 0,
                        new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed), KeyModifiers.None, 1));
                    reader.RaiseEvent(new PointerReleasedEventArgs(reader, pointer, window, point, 1,
                        new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.LeftButtonReleased), KeyModifiers.None, MouseButton.Left));
                }
                else if (input == "keyboard") reader.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Right });
                else window.FindControl<MenuItem>("NextPageMenu")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            }
            foreach (var input in new[] { "mouse", "keyboard", "menu" })
            foreach (var slow in new[] { false, true })
            {
                var request = decoder.Requests.Count;
                Navigate(input);
                expectedPage++;
                WaitUntil(() => decoder.Requests.Count == request + 1);
                if (!slow) Complete(request);
                var previous = effect.Progress; var wraps = 0;
                for (var tick = 0; tick < 55; tick++)
                {
                    Pump(Task.Delay(10));
                    var current = effect.Progress;
                    if (effect.IsVisible && current < previous - 0.5) wraps++;
                    previous = current;
                }
                Check(wraps == 0 && (slow ? effect.IsVisible && effect.Progress == 1 && !effect.ContentReady : !effect.IsVisible && Ready()),
                    $"One {input} action plays one turn without restarting for a {(slow ? "late" : "ready")} image");
                if (slow)
                {
                    Navigate(input); expectedPage++;
                    Check(session.Index == expectedPage && effect.Progress < 0.02,
                        $"A new {input} on a slow white sheet advances its target and immediately starts a fresh animation");
                    Pump(Task.Delay(80)); Navigate(input); expectedPage++;
                    Check(session.Index == expectedPage && effect.Progress < 0.02,
                        $"Another {input} during animation advances once without queuing deferred animations");
                    WaitUntil(() => decoder.Requests.Count == request + 2);
                    Pump(Task.Delay(800));
                    Check(session.Index == expectedPage && decoder.Requests.Count == request + 2 && effect.Progress == 1,
                        $"Without further {input} the final slow target and completed animation stay still");
                    Complete(request); Pump(Task.Delay(30));
                    Check(effect.IsVisible && !Ready(), $"The cancelled {input} target cannot publish a late image");
                    request++;
                    Complete(request);
                }
                WaitUntil(Ready);
                Check(session.Index == expectedPage && decoder.Requests.Count == request + 1 && !effect.IsVisible
                    && ReferenceEquals(first.Source, decoder.Requests[request].Completion.Task.Result),
                    $"The {input} action advances one page and publishes its image without an extra turn");
            }
        }
        finally { window.Close(); }
    }
    private static void CheckCachedTurn(string fixture)
    {
        var area = Path.Combine(fixture, "page-turn-animation");
        var window = new MainWindow(new RecentFilesStore(Path.Combine(area, "cache-turn-recent.json")))
            { ShowInTaskbar = false, Opacity = 0, Position = new PixelPoint(-20000, -20000) };
        window.Show();
        try
        {
            Pump((Task)typeof(MainWindow).GetMethod("OpenFilePath", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window,
                new object[] { Path.Combine(area, "page0.png") })!);
            var cache = (ReadingPageCache)typeof(MainWindow).GetField("pageCache", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(window)!;
            Layout(window); Pump(Task.Delay(300));
            // This checks cache-hit animation. Warm through normal foreground reads so
            // system pressure may still stop speculative prefetch without invalidating the setup.
            const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
            var session=(ReadingSession)typeof(MainWindow).GetField("reading",flags)!.GetValue(window)!;
            var size=(PageDecodeSize)typeof(MainWindow).GetMethod("GetPageDecodeSize",flags)!.Invoke(window,null)!;
            WarmReadingCache(cache, session.Pages.Take(6), size);
            Check(cache.ContainsAll(session.Pages.Take(6),size),"Cache-hit animation starts with all six required pages cached");
            var effect = window.FindControl<PageTurnOverlay>("PageTurnEffect")!;
            var decodes = cache.DecodeCount;
            window.FindControl<MenuItem>("NextPageMenu")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Pump(Task.Delay(80));
            Check(effect.IsVisible && effect.ContentReady && effect.Progress > 0 && cache.DecodeCount == decodes,
                "A cached ordinary turn starts with actual next content immediately without debounce or a new decode");
            window.FindControl<MenuItem>("NextPageMenu")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Pump(Task.Delay(60));
            Check(effect.IsVisible && !effect.UseCurrentImageForPreview && !effect.ContentReady && cache.DecodeCount == decodes,
                "Rapid input following a cache hit switches to white paper without decoding intermediate pages");
        }
        finally { window.Close(); }
    }
    private static void WarmReadingCache(ReadingPageCache cache, IEnumerable<ContentItem> pages, PageDecodeSize size)
    {
        foreach (var page in pages)
        {
            var read = cache.ReadAsync(page.Location, size, CancellationToken.None);
            Pump(read);
            read.Result.Dispose();
        }
    }

    private sealed class ControlledSpreadDecoder : IPageDecoder
    {
        private readonly System.Collections.Concurrent.ConcurrentQueue<(ContentLocation Location, TaskCompletionSource<Bitmap> Completion, CancellationToken Token)> requests = new();
        public IReadOnlyList<(ContentLocation Location, TaskCompletionSource<Bitmap> Completion, CancellationToken Token)> Requests => requests.ToArray();
        public Task<Bitmap> DecodeAsync(ContentLocation location, CancellationToken token)
        {
            var completion = new TaskCompletionSource<Bitmap>(TaskCreationOptions.RunContinuationsAsynchronously);
            requests.Enqueue((location, completion, token));
            return completion.Task; // Deliberately ignores cancellation to exercise late-result disposal.
        }
    }

    private static void CheckReadingModes(string fixture)
    {
        var area = Directory.CreateDirectory(Path.Combine(fixture, "reading-modes")).FullName;
        for (var i = 1; i <= 5; i++) File.Copy(Path.Combine(fixture, "dimensions.bmp"), Path.Combine(area, $"{i}.bmp"));
        var archivePath = Path.Combine(area, "pages.zip");
        using (var archive = ZipFile.Open(archivePath, ZipArchiveMode.Create))
        {
            using (var input = File.OpenRead(Path.Combine(fixture, "dimensions.bmp")))
            using (var output = archive.CreateEntry("1.bmp").Open()) input.CopyTo(output);
            using (var writer = new StreamWriter(archive.CreateEntry("2.jpg").Open())) writer.Write("damaged picture with valid ZIP CRC");
            using (var input = File.OpenRead(Path.Combine(fixture, "dimensions.bmp")))
            using (var output = archive.CreateEntry("3.bmp").Open()) input.CopyTo(output);
        }
        var window = new MainWindow(new RecentFilesStore(Path.Combine(area, "recent.json")), accessErrors: new RecordingAccessErrors(),
            thumbnailSettings: new ThumbnailSettingsStore(Path.Combine(area, "thumb.json")))
            { Width = 1100, Height = 800, ShowInTaskbar = false, Opacity = 0, Position = new PixelPoint(-20000, -20000) };
        window.Show();
        try
        {
            var open = typeof(MainWindow).GetMethod("OpenFilePath", BindingFlags.NonPublic | BindingFlags.Instance)!;
            var session = (ReadingSession)typeof(MainWindow).GetField("reading", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(window)!;
            var first = window.FindControl<Image>("PageImage")!;
            var second = window.FindControl<Image>("SecondPageImage")!;
            var layout = window.FindControl<MenuItem>("PageLayoutMenu")!;
            var direction = window.FindControl<MenuItem>("ReadingDirectionMenu")!;
            var reader = window.FindControl<Grid>("ReaderArea")!;
            bool Ready() => !window.FindControl<Border>("ReadingLoadingIndicator")!.IsVisible
                && !window.FindControl<Control>("PageTurnEffect")!.IsVisible
                && typeof(MainWindow).GetField("displayedPageNumbers", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(window)
                    is ValueTuple<int, int, int, int> shown && shown.Item1 == session.Index
                && shown.Item2 == session.SpreadStart && shown.Item3 == session.SpreadEnd;
            void Click(string name) => window.FindControl<MenuItem>(name)!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            void Open(string path) { Pump((Task)open.Invoke(window, new object[] { path })!); WaitUntil(() => Ready() && first.Source is not null); Layout(window); }
            void PairLoaded() { WaitUntil(() => Ready() && first.Source is not null && second.Source is not null); Layout(window); }
            void PressKey(Key key) => reader.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = key });
            void Mouse(MouseButton button)
            {
                var pointer = new Avalonia.Input.Pointer(85, PointerType.Mouse, true);
                var point = reader.TranslatePoint(new Point(30, 30), window)!.Value;
                var right = button == MouseButton.Right;
                reader.RaiseEvent(new PointerPressedEventArgs(reader, pointer, window, point, 0,
                    new PointerPointProperties(right ? RawInputModifiers.RightMouseButton : RawInputModifiers.LeftMouseButton,
                        right ? PointerUpdateKind.RightButtonPressed : PointerUpdateKind.LeftButtonPressed), KeyModifiers.None, 1));
                reader.RaiseEvent(new PointerReleasedEventArgs(reader, pointer, window, point, 1,
                    new PointerPointProperties(RawInputModifiers.None, right ? PointerUpdateKind.RightButtonReleased : PointerUpdateKind.LeftButtonReleased), KeyModifiers.None, button));
            }
            Check(!layout.IsEnabled && !direction.IsEnabled, "Layout and reading direction are unavailable without an active reading session");
            Open(Path.Combine(area, "1.bmp"));
            Check(layout.IsEnabled && direction.IsEnabled && !second.IsVisible && session.Index == 0, "Single-page reading enables layout and direction actions");
            Click("PageLayoutMenu"); PairLoaded();
            Check(session.Index == 0 && Grid.GetColumn(first) == 0 && Grid.GetColumn(second) == 1
                && window.FindControl<TextBlock>("PageNumberText")!.Text == "页码：1–2 / 5",
                "Double-page switch retains the active page and pairs consecutive portraits in rightward order");
            Check((string?)layout.Header == "页面布局：单页" && !window.FindControl<MenuItem>("PreviousPageMenu")!.IsEnabled,
                "Layout action text and first-spread boundaries update together");
            Click("NextPageMenu"); PairLoaded();
            Check(session.Index == 2 && window.FindControl<TextBlock>("PageNumberText")!.Text == "页码：3–4 / 5",
                "Next-page menu advances an entire spread");
            Click("ReadingDirectionMenu"); PairLoaded();
            Check(session.Index == 2 && Grid.GetColumn(first) == 1 && Grid.GetColumn(second) == 0 && (string?)direction.Header == "切换翻页方向",
                "Leftward reading reverses spread placement without changing the active page");
            PressKey(Key.Left); WaitUntil(() => Ready() && first.Source is not null); Layout(window);
            Check(session.Index == 4 && !second.IsVisible && second.Source is null && !window.FindControl<MenuItem>("NextPageMenu")!.IsEnabled,
                "Left key advances leftward reading to a single odd final page without a stale partner");
            PressKey(Key.Right); PairLoaded();
            Check(session.Index == 2, "Right key moves backward in leftward reading");
            Mouse(MouseButton.Right); WaitUntil(() => Ready() && first.Source is not null);
            Check(session.Index == 4, "Right mouse button advances leftward reading");
            Mouse(MouseButton.Left); PairLoaded();
            Check(session.Index == 2, "Left mouse button returns to the previous leftward spread");
            Click("PreviousPageMenu"); PairLoaded();
            Check(session.Index == 0, "Logical previous-page menu is independent of physical reading direction");
            var jump = window.FindControl<TextBox>("PageJumpInput")!; jump.Text = "4";
            window.FindControl<Button>("PageJumpButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            WaitUntil(() => Ready() && first.Source is not null);
            Check(session.Index == 3 && session.SpreadStart == 3 && session.SpreadEnd == 3
                && window.FindControl<Border>("VacantPage")!.IsVisible, "Page-number jump isolates the requested portrait and supplies its white partner");
            Click("PageLayoutMenu"); WaitUntil(() => Ready() && first.Source is not null);
            Check(session.Index == 3 && !second.IsVisible && second.Source is null && session.RightToLeft,
                "Switching back to single-page mode preserves the requested page and direction");
            PressKey(Key.Left); WaitUntil(() => Ready() && first.Source is not null);
            Check(session.Index == 4, "Leftward keyboard mapping also works for single pages");
            Click("ReadingDirectionMenu"); WaitUntil(() => Ready() && first.Source is not null);
            PressKey(Key.Left); WaitUntil(() => Ready() && first.Source is not null);
            Check(session.Index == 3 && !session.RightToLeft, "Returning to rightward mode restores the original physical navigation mapping");
            Open(Path.Combine(area, "1.bmp"));
            Click("PageLayoutMenu"); PairLoaded(); Click("ActualSizeMenu"); Layout(window);
            Check(Math.Abs(first.Width * window.RenderScaling - 2) < 0.001 && Math.Abs(first.Height * window.RenderScaling - 3) < 0.001
                && Math.Abs(second.Width * window.RenderScaling - 2) < 0.001 && Math.Abs(second.Height * window.RenderScaling - 3) < 0.001,
                "Actual-size mode sizes both page images independently using original pixels");
            Click("FitMenu"); Layout(window);
            Check(first.Width + second.Width + 8 <= reader.Bounds.Width + 1 && first.Height <= reader.Bounds.Height + 1,
                "Fit mode fits the complete pair within the available reading area");
            using (var screenshot = new RenderTargetBitmap(new PixelSize((int)window.ClientSize.Width, (int)window.ClientSize.Height)))
            { screenshot.Render((Control)window.Content!); screenshot.Save(Path.Combine(Path.GetTempPath(), "LazyCat-double-page-preview.png")); }
            Open(archivePath);
            Check(session.DoublePage && !session.RightToLeft && first.Source is Bitmap { PixelSize.Width: 2 }
                && !second.IsVisible && window.FindControl<Border>("VacantPage")!.IsVisible,
                "ZIP double-page reading gives a healthy portrait its white partner before an independent damaged member");
            Click("NextPageMenu"); WaitUntil(() => Ready() && FilePlaceholderPages.IsPlaceholder(first.Source as Bitmap));
            Check(session.Index == 1 && !second.IsVisible && !window.FindControl<Border>("VacantPage")!.IsVisible
                && first.Width == FilePlaceholderPages.Width && first.Height == FilePlaceholderPages.Height,
                "A damaged member occupies an independent group and preserves its native-icon size");
            Click("NextPageMenu"); WaitUntil(() => Ready() && first.Source is not null);
            Check(session.Index == 2 && !second.IsVisible ,
                "ZIP final-page navigation clears the former partner");
            Click("PageLayoutMenu"); Click("PageLayoutMenu"); Click("ReadingDirectionMenu"); Click("PageLayoutMenu");
            WaitUntil(() => Ready() && first.Source is not null); Layout(window);
            Check(!session.DoublePage && session.RightToLeft && !second.IsVisible && second.Source is null && session.Index == 2,
                "Rapid layout and direction changes reject late partner results without losing the current page");
        }
        finally { window.Close(); }
    }

    private static void CheckResolvedReadingGroups(string fixture)
    {
        var area = Directory.CreateDirectory(Path.Combine(fixture, "resolved-groups")).FullName;
        for (var i = 1; i <= 7; i++) File.Copy(Path.Combine(fixture, "dimensions.bmp"), Path.Combine(area, $"page{i}.bmp"));
        var flags = BindingFlags.NonPublic | BindingFlags.Instance;
        var window = new MainWindow(new RecentFilesStore(Path.Combine(area, "recent.json")))
            { ShowInTaskbar = false, Opacity = 0, Position = new PixelPoint(-20000, -20000) };
        window.Show();
        try
        {
            Pump((Task)typeof(MainWindow).GetMethod("OpenFilePath", flags)!.Invoke(window, new object[] { Path.Combine(area, "page1.bmp") })!);
            var session = (ReadingSession)typeof(MainWindow).GetField("reading", flags)!.GetValue(window)!;
            typeof(MainWindow).GetField("pageTurnAnimationEnabled", flags)!.SetValue(window, false);
            session.DoublePage = true;
            Check(session.TrySetDoublePageLayout(ReadingLayout.FromGroupSizes(7, new[] { 2, 1, 1, 1, 2 }), session.SequenceVersion),
                "Resolved layout publishes against the active sequence version");
            void Ready(int start, int count)
            {
                WaitUntil(() => session.Group == new ReadingGroup(start, count)
                    && !window.FindControl<Border>("ReadingLoadingIndicator")!.IsVisible
                    && window.FindControl<Image>("PageImage")!.Source is not null);
                Layout(window);
                Check(window.FindControl<Image>("SecondPageImage")!.IsVisible == (count == 2) && session.DoublePage,
                    "Rendering follows the resolved group without changing the double-page preference");
                var cache = (ReadingPageCache)typeof(MainWindow).GetField("pageCache", flags)!.GetValue(window)!;
                Check(cache.Count <= 6 && cache.CachedBytes <= 128L * 1024 * 1024,
                    "Resolved grouping retains the existing image-cache count and byte budgets");
            }
            typeof(MainWindow).GetMethod("ShowPage", flags)!.Invoke(window, null);
            Ready(0, 2);
            foreach (var start in new[] { 2, 3, 4, 5 })
            {
                window.FindControl<MenuItem>("NextPageMenu")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                Ready(start, start == 5 ? 2 : 1);
            }
            Check(window.FindControl<TextBlock>("PageNumberText")!.Text == "页码：6–7 / 7"
                && !window.FindControl<MenuItem>("NextPageMenu")!.IsEnabled,
                "Resolved final groups retain source-image numbering and the last-page boundary");
            foreach (var start in new[] { 4, 3, 2, 0 })
            {
                window.FindControl<MenuItem>("PreviousPageMenu")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                Ready(start, start == 0 ? 2 : 1);
            }
            Check(!window.FindControl<MenuItem>("PreviousPageMenu")!.IsEnabled,
                "Resolved groups return to the same first group without an overlapping or skipped page");
        }
        finally { window.Close(); }
    }

    private static void CheckAppearance(string fixture)
    {
        var application = Application.Current!;
        var original = application.RequestedThemeVariant;
        var settingsPath = Path.Combine(fixture, "appearance.json");
        var settings = new ThemeSettingsStore(settingsPath);
        Check(settings.Load() == AppearanceMode.Light, "Missing appearance preference defaults to light");
        File.WriteAllText(settingsPath, "999");
        Check(settings.Load() == AppearanceMode.Light, "Unknown appearance preference safely defaults to light");
        File.WriteAllText(settingsPath, "broken json");
        Check(settings.Load() == AppearanceMode.Light, "Damaged appearance preference safely defaults to light");
        var window = new MainWindow(new RecentFilesStore(Path.Combine(fixture, "appearance-recent.json")), themeSettings: settings)
            { ShowInTaskbar = false, Opacity = 0, Position = new PixelPoint(-20000, -20000) };
        var companion = new Window { Width = 300, Height = 100, ShowInTaskbar = false, Opacity = 0,
            Position = new PixelPoint(-20000, -20000), Content = new TextBlock { Text = "Theme companion" } };
        window.Show(); companion.Show();
        try
        {
            Pump((Task)typeof(MainWindow).GetMethod("OpenFilePath", BindingFlags.NonPublic | BindingFlags.Instance)!
                .Invoke(window, new object[] { Path.Combine(fixture, "dimensions.bmp") })!);
            WaitUntil(() => window.FindControl<Image>("PageImage")!.Source is not null);
            var reader = window.FindControl<Grid>("ReaderArea")!;
            var ring = window.FindControl<ReadingHoldIndicator>("ReadingHoldProgress")!;
            application.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Dark;
            foreach (var (mode, variant, background) in new[]
            {
                (AppearanceMode.Light, Avalonia.Styling.ThemeVariant.Light, "#E7E8EA"),
                (AppearanceMode.Dark, Avalonia.Styling.ThemeVariant.Dark, "#303238")
            })
            {
                var before = window.FindControl<Image>("PageImage")!.Source;
                window.FindControl<Button>("SidebarThemeButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Layout(window, 1100, 800); Dispatcher.UIThread.RunJobs();
                Check(application.RequestedThemeVariant == variant && companion.ActualThemeVariant == variant
                    && window.FindControl<TextBlock>("SidebarThemeLabel")!.Text == (mode == AppearanceMode.Dark ? "浅色" : "暗色") && new ThemeSettingsStore(settingsPath).Load() == mode,
                    $"{mode} appearance updates all windows, toggle label and the saved preference");
                Check((reader.Background as ISolidColorBrush)?.Color == Color.Parse(background)
                    && ReferenceEquals(before, window.FindControl<Image>("PageImage")!.Source),
                    $"{mode} appearance recolours the reader without reloading the displayed image");
                Color Resource(string key)
                {
                    application.Resources.TryGetResource(key, window.ActualThemeVariant, out var value);
                    return ((ISolidColorBrush)value!).Color;
                }
                static double Luminance(Color color)
                {
                    static double Channel(byte value) { var number = value / 255d; return number <= 0.04045 ? number / 12.92 : Math.Pow((number + 0.055) / 1.055, 2.4); }
                    return 0.2126 * Channel(color.R) + 0.7152 * Channel(color.G) + 0.0722 * Channel(color.B);
                }
                static double Contrast(Color first, Color second)
                {
                    var a = Luminance(first); var b = Luminance(second);
                    return (Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05);
                }
                foreach (var surface in new[] { "LazyCatToolbarBrush", "LazyCatStatusBrush", "LazyCatSidebarBrush", "LazyCatInspectorBrush", "LazyCatHeaderBrush", "LazyCatSelectionBrush" })
                    Check(Contrast(Resource("LazyCatSecondaryTextBrush"), Resource(surface)) >= 4.5
                        && Contrast(Resource("LazyCatTextBrush"), Resource(surface)) >= 4.5,
                        $"{mode} main and secondary text remain readable on {surface}");
                Check(Contrast(Resource("LazyCatReaderSecondaryTextBrush"), Resource("LazyCatReaderBrush")) >= 4.5
                    && Contrast(Resource("LazyCatErrorBrush"), Resource("LazyCatErrorSurfaceBrush")) >= 4.5,
                    $"{mode} reader labels and error notices retain readable contrast");
                Check((ring.RingBrush as ISolidColorBrush)?.Color == Resource("LazyCatHoldBrush"),
                    $"{mode} hold indicator uses its live theme colour");
                window.FindControl<Button>("SidebarSettingsButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                WaitUntil(() => window.OwnedWindows.Any(owned => owned.Content is ScrollViewer { Content: PreviewSettingsPanel }));
                var settingsWindow = window.OwnedWindows.Single(owned => owned.Content is ScrollViewer { Content: PreviewSettingsPanel });
                typeof(MainWindow).GetMethod("ShowSettingsCloseHint", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, null);
                var notice = settingsWindow.GetVisualDescendants().OfType<FloatingNotice>().Single();
                var noticeColor = ((ISolidColorBrush)notice.Children.OfType<Border>().Single().Background!).Color;
                var deletionColor = ((ISolidColorBrush)window.FindControl<Border>("ArchiveDeletionNotice")!.Background!).Color;
                Check(notice.GetVisualDescendants().OfType<TextBlock>().Any(label => label.Text == "按 ESC 关闭设置面板")
                    && noticeColor == deletionColor && noticeColor.A is > 0 and < 255
                    && (mode == AppearanceMode.Light ? noticeColor.R < 64 : noticeColor.R > 192),
                    $"{mode} settings and deletion feedback share the same contrasting translucent surface");
                settingsWindow.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
                WaitUntil(() => !settingsWindow.IsVisible);
                ring.IsVisible = true; ring.Progress = 0.6;
                Canvas.SetLeft(ring, 60); Canvas.SetTop(ring, 60);
                Layout(window, 1100, 800);
                using (var preview = new RenderTargetBitmap(new PixelSize(1100, 800)))
                {
                    window.Opacity = 1;
                    try { preview.Render(window); preview.Save(Path.Combine(Path.GetTempPath(), $"LazyCat-appearance-{mode}.png")); }
                    finally { window.Opacity = 0; ring.IsVisible = false; }
                }
            }
            Check(window.FindControl<MenuItem>("AppearanceMenu") is null && window.FindControl<MenuItem>("SystemThemeMenu") is null,
                "Theme selection is a direct rail toggle with no menu or system-following option");
            settings.Save(AppearanceMode.System);
            Check(settings.Load() == AppearanceMode.Light, "The legacy system-following preference migrates to explicit light mode");
        }
        finally { window.Close(); companion.Close(); application.RequestedThemeVariant = original; }
    }

    private static void CheckReadingNavigation(string fixture)
    {
        var area = Directory.CreateDirectory(Path.Combine(fixture, "reading-navigation")).FullName;
        var first = Directory.CreateDirectory(Path.Combine(area, "chapter1")).FullName;
        var second = Directory.CreateDirectory(Path.Combine(area, "chapter2")).FullName;
        var last = Directory.CreateDirectory(Path.Combine(area, "chapter10")).FullName;
        for (var i = 1; i <= 3; i++)
            File.Copy(Path.Combine(fixture, "dimensions.bmp"), Path.Combine(first, $"page{i}.bmp"));
        File.Copy(Path.Combine(fixture, "dimensions.bmp"), Path.Combine(second, "page1.bmp"));
        File.WriteAllText(Path.Combine(area, "chapter3.txt"), "not a folder");
        var window = new MainWindow(new RecentFilesStore(Path.Combine(area, "recent.json")),
            new SortSettingsStore(Path.Combine(area, "sort.json")),
            thumbnailSettings: new ThumbnailSettingsStore(Path.Combine(area, "thumb.json")))
            { ShowInTaskbar = false, Opacity = 0, Position = new PixelPoint(-20000, -20000) };
        window.Show();
        try
        {
            var openFile = typeof(MainWindow).GetMethod("OpenFilePath", BindingFlags.NonPublic | BindingFlags.Instance)!;
            var openDirectory = typeof(MainWindow).GetMethod("OpenDirectory", BindingFlags.NonPublic | BindingFlags.Instance,
                null, new[] { typeof(string), typeof(string) }, null)!;
            var adjacent = typeof(MainWindow).GetMethod("NavigateAdjacentFolder", BindingFlags.NonPublic | BindingFlags.Instance)!;
            var refresh = typeof(MainWindow).GetMethod("RefreshAdjacentFoldersAsync", BindingFlags.NonPublic | BindingFlags.Instance)!;
            var session = (ReadingSession)typeof(MainWindow).GetField("reading", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(window)!;
            var reader = window.FindControl<Grid>("ReaderArea")!;
            var image = window.FindControl<Image>("PageImage")!;
            var previous = window.FindControl<MenuItem>("PreviousPageMenu")!;
            var next = window.FindControl<MenuItem>("NextPageMenu")!;
            var previousFolder = window.FindControl<MenuItem>("PreviousFolderMenu")!;
            var nextFolder = window.FindControl<MenuItem>("NextFolderMenu")!;
            Check(!previous.IsEnabled && !next.IsEnabled && !previousFolder.IsEnabled && !nextFolder.IsEnabled,
                "Reading navigation is disabled without a directory or pages");
            Pump((Task)openFile.Invoke(window, new object[] { Path.Combine(first, "page1.bmp") })!);
            Layout(window);
            Check(!previous.IsEnabled && next.IsEnabled, "Page menus reflect the first-page boundary");
            next.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Check(session.Index == 1 && previous.IsEnabled && next.IsEnabled, "Next-page menu advances through the shared reading session");
            previous.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Check(session.Index == 0, "Previous-page menu returns through the shared reading session");
            void MouseClick(Control source, MouseButton button, bool drag = false, bool hold = false)
            {
                var pointer = new Avalonia.Input.Pointer(79, PointerType.Mouse, true);
                var point = reader.TranslatePoint(new Point(45, 45), window)!.Value;
                var pressed = button == MouseButton.Right ? RawInputModifiers.RightMouseButton : RawInputModifiers.LeftMouseButton;
                source.RaiseEvent(new PointerPressedEventArgs(source, pointer, window, point, 0,
                    new PointerPointProperties(pressed, button == MouseButton.Right
                        ? PointerUpdateKind.RightButtonPressed : PointerUpdateKind.LeftButtonPressed), KeyModifiers.None, 1));
                if (drag)
                    source.RaiseEvent(new PointerEventArgs(InputElement.PointerMovedEvent, source, pointer, window,
                        point + new Vector(30, 0), 1, new PointerPointProperties(pressed, PointerUpdateKind.Other), KeyModifiers.None));
                var feedback = window.FindControl<ReadingHoldIndicator>("ReadingHoldProgress")!;
                Check(!feedback.IsVisible, "Pressing does not flash hold feedback during a short click");
                if (hold)
                {
                    Pump(Task.Delay(300));
                    Check(feedback.IsVisible == !drag && (drag || feedback.Progress is > 0 and < 1),
                        "Hold progress appears after the delay and is suppressed by dragging");
                    if (!drag)
                    {
                        Layout(window);
                        using var preview = new RenderTargetBitmap(new PixelSize(800, 600));
                        window.Opacity = 1;
                        try { preview.Render(window); preview.Save(Path.Combine(Path.GetTempPath(), "LazyCat-reading-hold-preview.png")); }
                        finally { window.Opacity = 0; }
                    }
                    Pump(Task.Delay(400));
                }
                source.RaiseEvent(new PointerReleasedEventArgs(source, pointer, window, point, 2,
                    new PointerPointProperties(RawInputModifiers.None, button == MouseButton.Right
                        ? PointerUpdateKind.RightButtonReleased : PointerUpdateKind.LeftButtonReleased), KeyModifiers.None, button));
            }
            MouseClick(image, MouseButton.Left);
            Check(session.Index == 1, "Left click on a reading image turns to the next page exactly once");
            MouseClick(reader, MouseButton.Right);
            Check(session.Index == 0 && reader.ContextMenu is null, "Right click on reading canvas turns back without a browsing context menu");
            MouseClick(reader, MouseButton.Right, hold: true);
            Check(!window.FindControl<ReadingHoldIndicator>("ReadingHoldProgress")!.IsVisible,
                "Completing the hold hides its progress indicator");
            Check(!window.FindControl<TextBlock>("ReadingContextHint")!.IsEffectivelyVisible,
                "The hold-menu shortcut belongs to the welcome screen, not the reading status bar");
            Check(session.Index == 0 && reader.ContextMenu?.IsOpen == true
                && !reader.ContextMenu.Items.OfType<MenuItem>().Any(item => item.Header as string == "重命名"),
                "Holding right mouse opens a current-page context menu without turning on release");
            reader.ContextMenu!.Close(); reader.ContextMenu = null;
            MouseClick(reader, MouseButton.Right, drag: true, hold: true);
            Check(session.Index == 0 && reader.ContextMenu is null, "Moving a held right button cancels both context opening and page turns");
            MouseClick(reader, MouseButton.Right);
            Check(session.Index == 0, "Mouse previous-page action does not wrap at the first page");
            MouseClick(reader, MouseButton.Left, drag: true);
            Check(session.Index == 0, "Dragging away and back does not become a reading click");
            var scrollBar = window.FindControl<ScrollViewer>("ImageViewer")!.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.ScrollBar>().First();
            MouseClick(scrollBar, MouseButton.Left);
            Check(session.Index == 0, "Reading scrollbar clicks do not turn pages");
            MouseClick(window.FindControl<TextBox>("PageJumpInput")!, MouseButton.Left);
            Check(session.Index == 0, "Page input clicks do not turn pages");
            next.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            next.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            MouseClick(reader, MouseButton.Left);
            Check(session.Index == 2 && !next.IsEnabled, "Next-page menu and mouse stop at the last page");
            Pump((Task)refresh.Invoke(window, null)!);
            Check(!previousFolder.IsEnabled && nextFolder.IsEnabled && ToolTip.GetTip(nextFolder) is null,
                "Adjacent folders use natural directory order and disable the first-folder boundary");
            window.FindControl<MenuItem>("ActualSizeMenu")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            nextFolder.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            var viewer = window.FindControl<ScrollViewer>("ImageViewer")!;
            var status = window.FindControl<TextBlock>("StatusText")!;
            WaitUntil(() => window.FindControl<BreadcrumbBar>("CurrentPath")!.Text == second
                && viewer.IsVisible && image.Source is Bitmap && status.Text == "阅读中");
            Check(session.Index == 0 && image.Stretch == Stretch.Uniform, "Adjacent-folder navigation starts at the first image and restores window fit after original zoom");
            Pump((Task)adjacent.Invoke(window, new object[] { 1 })!);
            Check(window.FindControl<BreadcrumbBar>("CurrentPath")!.Text == last && window.FindControl<FileGrid>("FileList")!.IsVisible
                && session.Current is null, "An empty adjacent folder opens in browsing mode without being skipped");
            Check(!window.FindControl<Border>("ReadingFooter")!.IsVisible && window.FindControl<Border>("StatusBar")!.IsVisible,
                "Leaving reading hides only its controls while the status bar stays visible");
            Pump((Task)refresh.Invoke(window, null)!);
            Check(previousFolder.IsEnabled && !nextFolder.IsEnabled, "The last adjacent folder disables Next without wrapping");
            Pump((Task)adjacent.Invoke(window, new object[] { -1 })!);
            Check(window.FindControl<BreadcrumbBar>("CurrentPath")!.Text == second && window.FindControl<FileGrid>("FileList")!.IsVisible,
                "Previous adjacent folder preserves browsing mode");
            MouseClick(reader, MouseButton.Left);
            Check(window.FindControl<FileGrid>("FileList")!.IsVisible, "Browsing canvas clicks do not enter reading or turn pages");
            var sortMenu = window.FindControl<MenuItem>("SortMenu")!;
            sortMenu.Items.OfType<MenuItem>().Single(item => item.Header as string == "降序").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Pump((Task)refresh.Invoke(window, null)!);
            Check(ToolTip.GetTip(nextFolder) is null && ToolTip.GetTip(previousFolder) is null,
                "Adjacent folder menus remain free of hover hints after sorting");
            Directory.Delete(last, recursive: true);
            Pump((Task)adjacent.Invoke(window, new object[] { 1 })!);
            Check(window.FindControl<BreadcrumbBar>("CurrentPath")!.Text == second && !nextFolder.IsEnabled,
                "An adjacent action rechecks deleted targets and preserves the current directory");
            Pump((Task)openDirectory.Invoke(window, new object?[] { Path.GetPathRoot(area)!, null })!);
            Pump((Task)refresh.Invoke(window, null)!);
            Check(!previousFolder.IsEnabled && !nextFolder.IsEnabled, "Filesystem roots have no adjacent folder targets");
        }
        finally { window.Close(); }
    }

    private static void CheckThumbnailSizes(string fixture)
    {
        var area = Directory.CreateDirectory(Path.Combine(fixture, "thumbnail-sizes")).FullName;
        var store = new ThumbnailSettingsStore(Path.Combine(area, "settings.json"));
        Check(store.Load() == ThumbnailSize.Small, "Missing thumbnail settings default to small");
        store.Save(ThumbnailSize.Large);
        Check(new ThumbnailSettingsStore(Path.Combine(area, "settings.json")).Load() == ThumbnailSize.Large,
            "Thumbnail size survives a new settings store");
        File.WriteAllText(Path.Combine(area, "settings.json"), "{\"Size\":999}");
        Check(store.Load() == ThumbnailSize.Small, "Unknown persisted thumbnail sizes safely fall back to small");
        File.WriteAllText(Path.Combine(area, "settings.json"), "broken json");
        Check(store.Load() == ThumbnailSize.Small, "Damaged thumbnail settings safely fall back to small");
        var service = new ThumbnailService(new ContentSources(new LocalContentSource()));
        var samples = new List<FileEntry>();
        foreach (var dimensions in new[] { new PixelSize(600, 1200), new PixelSize(1200, 600), new PixelSize(800, 800) })
        {
            var path = Path.Combine(area, $"{dimensions.Width}x{dimensions.Height}.png");
            using (var image = new RenderTargetBitmap(dimensions))
            {
                var content = new Border { Width = dimensions.Width, Height = dimensions.Height, Background = Brushes.SteelBlue,
                    Child = new TextBlock { Text = $"{dimensions.Width} × {dimensions.Height}", FontSize = 55,
                        Foreground = Brushes.White, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center,
                        VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center } };
                content.Measure(new Size(dimensions.Width, dimensions.Height));
                content.Arrange(new Rect(0, 0, dimensions.Width, dimensions.Height));
                image.Render(content);
                image.Save(path);
            }
            var entry = new FileEntry(new ContentItem(ContentLocation.Local(path), Path.GetFileName(path), false, null));
            samples.Add(entry);
            foreach (var side in new[] { 128, 190, 256, 512 })
            {
                var request = service.ReadAsync(entry.Item, CancellationToken.None, side);
                Pump(request);
                using var thumbnail = request.GetAwaiter().GetResult();
                Check(thumbnail is not null && Math.Max(thumbnail.PixelSize.Width, thumbnail.PixelSize.Height) <= side
                    && Math.Max(thumbnail.PixelSize.Width, thumbnail.PixelSize.Height) >= side - 1,
                    $"{dimensions} thumbnail decode fits long edge {side} without cropping");
            }
            var preview = service.ReadAsync(entry.Item, CancellationToken.None, 512);
            Pump(preview);
            entry.SetThumbnail(preview.GetAwaiter().GetResult());
        }
        var grid = new FileGrid();
        using (var owner = new TestWindow(grid))
        {
            grid.SetEntries(samples);
            grid.FindControl<ListBox>("RowsList")!.Background = new SolidColorBrush(Color.Parse("#707070"));
            grid.Select(samples[0]);
            foreach (var size in Enum.GetValues<ThumbnailSize>())
            {
                grid.SetThumbnailSize(size);
                Layout(owner.Window);
                using var preview = new RenderTargetBitmap(new PixelSize(800, 600));
                preview.Render(grid);
                preview.Save(Path.Combine(Path.GetTempPath(), $"LazyCat-thumbnails-{size}.png"));
            }
        }
        var window = new MainWindow(new RecentFilesStore(Path.Combine(area, "recent.json")),
            new SortSettingsStore(Path.Combine(area, "sort.json")), thumbnailSettings: store)
            { ShowInTaskbar = false, Opacity = 0, Position = new PixelPoint(-20000, -20000) };
        window.Show();
        var menu = window.FindControl<MenuItem>("ThumbnailSizeMenu")!;
        var large = menu.Items.OfType<MenuItem>().Single(item => Equals(item.Tag, ThumbnailSize.Large));
        large.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Check(window.FindControl<FileGrid>("FileList")!.ThumbnailSize == ThumbnailSize.Large
            && store.Load() == ThumbnailSize.Large && menu.Items.OfType<MenuItem>().Count(item => item.IsChecked) == 1,
            "Thumbnail menu changes the shared grid, checks one size and persists the choice");
        window.Close();
        var restarted = new MainWindow(new RecentFilesStore(Path.Combine(area, "recent.json")), thumbnailSettings: store);
        Check(restarted.FindControl<FileGrid>("FileList")!.ThumbnailSize == ThumbnailSize.Large,
            "A new window restores the chosen thumbnail size");
        restarted.Show();
        restarted.Close();
        foreach (var sample in samples) sample.Dispose();
    }

    private static void CheckAutomaticLocations(string fixture)
    {
        var favorite = Directory.CreateDirectory(Path.Combine(fixture, "monitor-favorite")).FullName;
        Directory.CreateDirectory(Path.Combine(favorite, "child"));
        // Windows roots are drive letters; use a synthetic absent drive without touching real disks.
        var disk = OperatingSystem.IsWindows()
            ? Enumerable.Range('D', 'Z' - 'D' + 1).Select(letter => $"{(char)letter}:\\")
                .First(path => !DriveInfo.GetDrives().Any(drive => drive.Name.Equals(path, StringComparison.OrdinalIgnoreCase)))
            : Directory.CreateDirectory(Path.Combine(fixture, "monitor-disk")).FullName;
        // Production Windows navigation anchors descendants under their actual drive root.
        var initial = OperatingSystem.IsWindows()
            ? new[] { new BrowserLocation(Path.GetPathRoot(favorite)!, Path.GetPathRoot(favorite)!) }
            : new[] { new BrowserLocation("收藏", favorite, "个人收藏") };
        var diskSection = OperatingSystem.IsWindows() ? PlatformBrowserLocations.ExternalSection : "已连接磁盘";
        IReadOnlyList<BrowserLocation> snapshot = initial;
        var reads = 0;
        var fail = 0;
        var block = 0;
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        using var returned = new ManualResetEventSlim();
        var window = new MainWindow(new RecentFilesStore(Path.Combine(fixture, "monitor-recent.json")),
            new SortSettingsStore(Path.Combine(fixture, "monitor-sort.json")), locationProvider: () =>
            {
                Interlocked.Increment(ref reads);
                if (Volatile.Read(ref fail) != 0) throw new IOException("Temporary volume enumeration failure");
                if (Volatile.Read(ref block) != 0)
                {
                    entered.Set();
                    release.Wait();
                    returned.Set();
                }
                return Volatile.Read(ref snapshot);
            }, locationRefreshInterval: TimeSpan.FromMilliseconds(200))
            { ShowInTaskbar = false, Opacity = 0, Position = new PixelPoint(-20000, -20000) };
        window.Show();
        try
        {
            var open = typeof(MainWindow).GetMethod("OpenDirectory", BindingFlags.NonPublic | BindingFlags.Instance,
                null, new[] { typeof(string), typeof(string) }, null)!;
            Pump((Task)open.Invoke(window, new object?[] { favorite, null })!);
            var tree = window.FindControl<VirtualFolderTree>("FolderTree")!;
            FolderNode[] Roots() => tree.Items.OfType<FolderNode>()
                .SelectMany(node => node.IsSection ? node.Children.AsEnumerable() : new[] { node }).ToArray();
            var locationRoot = Roots().Single();
            var anchor = (FolderNode)tree.SelectedItem!;
            anchor.IsExpanded = true;
            Pump(anchor.LoadChildrenAsync());
            var child = anchor.Children.Single();
            var notifications = 0;
            tree.Items.OfType<FolderNode>().Single().PropertyChanged += (_, _) => notifications++;
            WaitUntil(() => Volatile.Read(ref reads) >= 3, 10000);
            Check(notifications == 0 && ReferenceEquals(tree.SelectedItem, anchor),
                "Unchanged automatic location checks leave the tree and selection untouched");
            Volatile.Write(ref fail, 1);
            var failedRead = Volatile.Read(ref reads) + 1;
            WaitUntil(() => Volatile.Read(ref reads) >= failedRead, 5000);
            Check(Roots().SequenceEqual(new[] { locationRoot }),
                "A temporary automatic enumeration failure preserves the last good sidebar");
            Volatile.Write(ref fail, 0);
            Volatile.Write(ref snapshot, initial.Append(new BrowserLocation("外接测试盘", disk, diskSection)).ToArray());
            WaitUntil(() => Roots().Any(root => root.Location.FilePath == disk), 10000);
            Check(anchor.IsExpanded && ReferenceEquals(Roots()[0], locationRoot)
                && ReferenceEquals(anchor.Children.Single(), child) && ReferenceEquals(tree.SelectedItem, anchor)
                && window.FindControl<BreadcrumbBar>("CurrentPath")!.Text == favorite,
                "A connected disk appears automatically while preserving expanded descendants and the current directory");
            Volatile.Write(ref snapshot, initial);
            WaitUntil(() => Roots().Length == 1, 10000);
            Check(ReferenceEquals(Roots().Single(), locationRoot) && ReferenceEquals(tree.SelectedItem, anchor),
                "A disconnected disk disappears automatically without navigating away from the selected folder");
            Volatile.Write(ref block, 1);
            WaitUntil(() => entered.IsSet, 5000);
            window.Close();
            Volatile.Write(ref snapshot, initial.Append(new BrowserLocation("过期结果", disk, diskSection)).ToArray());
            release.Set();
            WaitUntil(() => returned.IsSet);
            Pump(Task.Delay(100));
            Check(Roots().Length == 0 && tree.VisibleRowCount == 0,
                "Closing the window cancels the monitor and rejects an in-flight sidebar result");
        }
        finally { release.Set(); window.Close(); }
    }

    private static void CheckTreeIconRequests(string fixture)
    {
        Directory.CreateDirectory(Path.Combine(fixture, "first"));
        Directory.CreateDirectory(Path.Combine(fixture, "second"));
        var icons = new DeferredIcons();
        using var loader = new TreeSystemIconLoader(icons);
        var sources = new ContentSources(new LocalContentSource());
        var first = new FolderNode("first", ContentLocation.Local(Path.Combine(fixture, "first")), sources);
        var second = new FolderNode("second", ContentLocation.Local(Path.Combine(fixture, "second")), sources);
        var image = new Image();
        loader.Attach(image, first);
        loader.Attach(image, second);
        Check(icons.Requests.Count == 2 && icons.Requests[0].Token.IsCancellationRequested,
            "Recycling a tree row cancels the previous path's native icon request");
        var current = new RenderTargetBitmap(new PixelSize(2, 2));
        icons.Requests[1].Result.SetResult(current);
        WaitUntil(() => ReferenceEquals(image.Source, current));
        icons.Requests[0].Result.SetResult(new RenderTargetBitmap(new PixelSize(2, 2)));
        Pump(Task.Delay(20));
        Check(ReferenceEquals(image.Source, current), "An obsolete tree icon cannot overwrite a recycled row");
        loader.Refresh();
        Check(image.Source is null && icons.Requests.Count == 3,
            "Refreshing tree icons releases the displayed bitmap and reads the actual path again");
        icons.Requests[2].Result.SetResult(new RenderTargetBitmap(new PixelSize(2, 2)));
        WaitUntil(() => image.Source is not null);
        loader.Detach(image);
        Check(image.Source is null, "Detaching a tree row clears its native bitmap");
        loader.Attach(image, first);
        loader.Dispose();
        icons.Requests[3].Result.SetResult(new RenderTargetBitmap(new PixelSize(2, 2)));
        Pump(Task.Delay(20));
        Check(image.Source is null && icons.Requests[3].Token.IsCancellationRequested,
            "Closing the tree loader rejects an in-flight icon without keeping a path cache");

        var cover = new ControlledTreeSource();
        var folderIcons = new DeferredIcons();
        using var folder = new FileEntry(new ContentItem(first.Location, first.Name, true, null));
        using var thumbnails = new VisibleThumbnailLoader(new ThumbnailService(new ContentSources(cover)), folderIcons);
        thumbnails.SetVisible(new[] { folder });
        // The loader registers its bounded worker and checks availability asynchronously.
        // Still require the icon to be requested before any slow cover discovery starts.
        WaitUntil(() => folderIcons.Requests.Count == 1);
        Check(folderIcons.Requests.Count == 1 && cover.Requests.Count == 0,
            "Mac folders request their real icon before starting potentially slow cover discovery");
        var folderIcon = new RenderTargetBitmap(new PixelSize(2, 2));
        folderIcons.Requests[0].Result.SetResult(folderIcon);
        WaitUntil(() => cover.Requests.Count == 1);
        Check(ReferenceEquals(folder.SystemIcon, folderIcon) && folder.HasSystemIcon && !folder.ShowFolderIcon,
            "A slow folder cover leaves the real system icon visible instead of a yellow placeholder");
        cover.Requests[0].SetResult(Array.Empty<ContentItem>());
        Pump(Task.Delay(20));
        Check(ReferenceEquals(folder.SystemIcon, folderIcon) && folderIcons.Requests.Count == 1,
            "An empty folder retains its native icon without a duplicate icon lookup");
    }

    private sealed class DeferredIcons : ISystemIconProvider
    {
        public List<(CancellationToken Token, TaskCompletionSource<Bitmap?> Result)> Requests { get; } = new();
        public Task<Bitmap?> ReadAsync(ContentItem item, CancellationToken token)
        {
            var result = new TaskCompletionSource<Bitmap?>();
            Requests.Add((token, result));
            return result.Task; // Deliberately ignore cancellation to check late-result rejection.
        }
    }

    private static void CheckMacMenusAndLocations(MainWindow window)
    {
        Layout(window);
        var native = NativeMenu.GetMenu(window)!;
        Check(native is not null && NativeMenu.GetIsNativeMenuExported(window)
            && !window.FindControl<Menu>("MainMenu")!.IsVisible,
            "macOS exports the screen menu bar and removes the duplicate window menu");
        Check(native!.Items.OfType<NativeMenuItem>().Select(item => item.Header)
            .SequenceEqual(new[] { "文件", "查看", "缩放", "帮助" }),
            "The Mac menu contains File, View, Zoom and Help with native titles");
        NativeMenuItem Find(params string[] headers)
        {
            var menu = native;
            NativeMenuItem? result = null;
            foreach (var header in headers)
            {
                result = menu!.Items.OfType<NativeMenuItem>().Single(item => item.Header == header);
                menu = result.Menu;
            }
            return result!;
        }
        void Click(NativeMenuItem item)
        {
            var bridge = typeof(NativeMenuItem).GetInterfaces().Single(type => type.Name == "INativeMenuItemExporterEventsImplBridge");
            bridge.GetMethod("RaiseClicked")!.Invoke(item, null);
            Layout(window);
        }
        Check(Find("文件", "打开文件夹…").Gesture?.KeyModifiers == KeyModifiers.Meta
            && Find("查看", "刷新").Gesture?.Key == Key.R
            && Find("查看", "全屏").Gesture?.KeyModifiers == (KeyModifiers.Meta | KeyModifiers.Control),
            "Native menus display Command open/refresh and Control-Command fullscreen gestures");
        Check(!Find("查看", "上一页").IsEnabled && !Find("查看", "页面布局：双页").IsEnabled
            && Find("查看", "页面布局：双页").Menu is null,
            "Native menus preserve unavailable commands and unimplemented placeholders");
        Click(Find("查看", "排序方式", "大小"));
        Check(Find("查看", "排序方式", "大小").IsChecked && !Find("查看", "排序方式", "名称").IsChecked,
            "Dynamic native sorting menus survive source rebuilds and keep checkmarks current");
        Click(Find("查看", "排序方式", "名称"));
        Check(Find("文件").Menu!.Items.OfType<NativeMenuItem>().All(item => item.Header != "退出")
            && Find("帮助").Menu!.Items.OfType<NativeMenuItem>().Select(item => item.Header)
                .SequenceEqual(new[] { "赏赞", "版本说明" }),
            "Quit and About are reserved for the macOS application menu");
        typeof(MainWindow).GetMethod("InstallMacApplicationMenu", BindingFlags.NonPublic | BindingFlags.Instance)!
            .Invoke(window, new object[] { Application.Current! });
        var about = NativeMenu.GetMenu(Application.Current!)!.Items.OfType<NativeMenuItem>().Single(item => item.Header == ProductIdentity.About);
        var applicationItems = NativeMenu.GetMenu(Application.Current!)!.Items.OfType<NativeMenuItem>().ToArray();
        Check(applicationItems.Any(item => item.Header == ("退出 " + ProductIdentity.Name) && item.Gesture?.Key == Key.Q && item.Gesture.KeyModifiers == KeyModifiers.Meta)
            && applicationItems.Any(item => item.Header == "隐藏其他" && item.Gesture?.Key == Key.H
                && item.Gesture.KeyModifiers == (KeyModifiers.Meta | KeyModifiers.Alt)),
            "The application menu preserves standard Quit and Hide commands with Mac shortcuts");
        Click(about);
        Check(window.OwnedWindows.Single().Title == ProductIdentity.About && Application.Current!.Name == ProductIdentity.Name,
            "The application menu opens the shared About dialog with the current product name");
        window.OwnedWindows.Single().Close();
        Layout(window);
        var sections = window.FindControl<VirtualFolderTree>("FolderTree")!.Items.OfType<FolderNode>().ToArray();
        var roots = sections.SelectMany(section => section.Children).ToArray();
        var visibleIcons = (HashSet<Image>)typeof(MainWindow).GetField("visibleTreeIcons", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
        var treeImages = window.FindControl<VirtualFolderTree>("FolderTree")!.GetVisualDescendants().OfType<Image>()
            .Where(image => image.Name == "TreeSystemIcon" && visibleIcons.Contains(image)
                && image.DataContext is FolderNode { IsSection: false, IsPlaceholder: false }).ToArray();
        WaitUntil(() => treeImages.All(image => image.Source is Bitmap));
        Check(treeImages.Length > 0 && treeImages.All(image => image.Source is Bitmap { PixelSize.Width: 32 })
            && treeImages.All(image => ((Grid)image.Parent!).Children.OfType<Avalonia.Controls.Shapes.Path>().All(path => !path.IsVisible)),
            "Mac tree rows display 32-pixel system images without a vector showing through transparent pixels");
        var nativeSidebar = MacFinderSidebar.Read();
        var expectedLocations = PlatformBrowserLocations.GetLocations();
        Check(nativeSidebar is not null && sections.All(section => section.IsSection)
            && roots.Select(root => (root.Name, root.Location.FilePath))
                .SequenceEqual(expectedLocations.Select(item => (item.Name, item.Path)))
            && roots.All(root => root.Location.FilePath != "/dev" && !root.Location.FilePath.StartsWith("/System/Volumes/")),
            "Mac sections preserve the current Finder folder names and order without system mounts");
        var firstSection = sections.First(section => section.Children.Contains(roots[0]));
        Check(sections.All(section => section.LoadAttempt == 0),
            "Sidebar section expansion does not enumerate the system root");
        var updateRoots = typeof(MainWindow).GetMethod("UpdateLocationRoots", BindingFlags.NonPublic | BindingFlags.Instance)!;
        var reversed = expectedLocations.Reverse().ToArray();
        updateRoots.Invoke(window, new object[] { reversed });
        Check(window.FindControl<VirtualFolderTree>("FolderTree")!.Items.OfType<FolderNode>().SelectMany(section => section.Children)
            .SequenceEqual(reversed.GroupBy(item => item.Section).SelectMany(group => group.Select(item =>
                roots.Single(root => root.Name == item.Name && root.Location.FilePath == item.Path)))),
            "Refreshing sidebar order reuses existing folder nodes and their loaded state");
        updateRoots.Invoke(window, new object[] { expectedLocations });
        firstSection.IsExpanded = false;
        CheckMacSidebarRules();
        var anchor = roots.First();
        var synchronize = typeof(MainWindow).GetMethod("SynchronizeFolderTree", BindingFlags.NonPublic | BindingFlags.Instance)!;
        var request = (int)typeof(MainWindow).GetField("directoryRequest", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(window)!;
        Pump((Task)synchronize.Invoke(window, new object[] { anchor.Location, request, true })!);
        Check(ReferenceEquals(window.FindControl<VirtualFolderTree>("FolderTree")!.SelectedItem, anchor)
            && firstSection.IsExpanded && roots.All(root => !root.IsExpanded),
            "Opening a familiar location selects its direct entry without expanding the filesystem root");
        var beforeSectionClick = window.FindControl<BreadcrumbBar>("CurrentPath")!.Text;
        window.FindControl<VirtualFolderTree>("FolderTree")!.SelectedItem = firstSection;
        Layout(window);
        Check(window.FindControl<BreadcrumbBar>("CurrentPath")!.Text == beforeSectionClick && firstSection.LoadAttempt == 0,
            "Selecting a section heading cannot navigate to its backing root path");
        Check(!PlatformBrowserLocations.ContainsPath(anchor.Location.FilePath, anchor.Location.FilePath + "-other"),
            "Location matching respects path component boundaries");
        typeof(MainWindow).GetMethod("ResetStartupView", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, null);
        Check(window.FindControl<TextBlock>("OpenFileShortcut")!.Text == "⌘O"
            && window.FindControl<TextBlock>("ParentRefreshShortcut")!.Text == "⌫ / ⌘R",
            "Mac welcome instructions use the same native shortcuts as the menus");
        Check(window.FindControl<Grid>("NavigationBar")!.Bounds.Height == 48
            && window.FindControl<Button>("MacSidebarButton") is null
            && window.FindControl<Button>("MacInspectorButton") is null
            && window.FindControl<StackPanel>("MacWelcomeContent") is null
            && window.FindControl<StackPanel>("LegacyWelcomeContent")!.IsVisible,
            "Mac removes both duplicate sidebar buttons and retains the complete shortcut welcome panel");
        Layout(window);
        var searchBox = window.FindControl<TextBox>("SearchInput")!;
        var searchGlyph = window.FindControl<PathIcon>("MacSearchIcon")!;
        var textPresenter = searchBox.GetVisualDescendants().OfType<TextPresenter>().Single();
        Check(textPresenter.TranslatePoint(default, window)!.Value.X
            >= searchGlyph.TranslatePoint(new Point(searchGlyph.Bounds.Width, 0), window)!.Value.X,
            "The Mac search glyph does not overlap the input text or placeholder");
        foreach (var (theme, expected) in new[] { (Avalonia.Styling.ThemeVariant.Light, "#F3F3F5"), (Avalonia.Styling.ThemeVariant.Dark, "#29292D") })
        {
            window.RequestedThemeVariant = theme;
            Layout(window, 1100, 800);
            WaitUntil(() => visibleIcons.All(image => image.Source is Bitmap));
            Check((window.FindControl<DockPanel>("Sidebar")!.Background as ISolidColorBrush)?.Color == Color.Parse(expected)
                && window.SystemDecorations == SystemDecorations.Full,
                "Mac chrome follows " + theme + " appearance while retaining native window decorations");
            using var themed = new RenderTargetBitmap(new PixelSize(1100, 800));
            themed.Render((Control)window.Content!);
            themed.Save(Path.Combine(Path.GetTempPath(), "LazyCat-mac-ui-" + theme.ToString().ToLowerInvariant() + ".png"));
        }
        window.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Default;
        var snapshot = new RenderTargetBitmap(new PixelSize(1100, 800));
        using (snapshot)
        {
            Layout(window, 1100, 800);
            snapshot.Render((Control)window.Content!);
            snapshot.Save(Path.Combine(Path.GetTempPath(), "LazyCat-mac-locations-preview.png"));
        }
    }

    private static void CheckMacSidebarRules()
    {
        var home = Path.Combine(Path.GetTempPath(), "LazyCat-sidebar-rules-" + Guid.NewGuid().ToString("N"));
        var personal = Path.Combine(home, "My reading");
        var second = Path.Combine(home, "Second");
        var trash = Path.Combine(home, ".Trash");
        var cloud = Path.Combine(home, "Library", "Mobile Documents", "com~apple~CloudDocs");
        var disk = Path.Combine(home, "External disk");
        try
        {
            foreach (var path in new[] { personal, second, trash, cloud, disk }) Directory.CreateDirectory(path);
            var sidebar = new FinderSidebarSnapshot(new FinderSidebarItem[] {
                new("自定义阅读", personal), new("第二个收藏", second), new("重复", personal),
                new("失效", Path.Combine(home, "gone")), new("废纸篓", trash), new("隔空投送", null), new("共享", null)
            }, new FinderSidebarItem[] { new("iCloud", null), new("个人目录", home) });
            var locations = PlatformBrowserLocations.BuildMacLocations(sidebar, home, new[] { ("/", "Startup") });
            Check(locations.Select(item => item.Name).SequenceEqual(new[] { "自定义阅读", "第二个收藏", "iCloud 云盘", "个人目录" })
                && locations.Select(item => item.Section).SequenceEqual(new[] { "个人收藏", "个人收藏", "位置", "位置" }),
                "Finder custom ordering survives filtering of virtual, trash, missing and duplicate entries; hidden startup disk stays hidden");
            var mounted = PlatformBrowserLocations.BuildMacLocations(sidebar, home, new[] { (disk, "外接阅读盘") });
            Check(mounted.Last() is { Name: "外接阅读盘", Section: "已连接磁盘" }
                && !locations.Any(item => item.Path == disk),
                "Connected disk enumeration adds a disk section and removes unmounted entries on the next snapshot");
            var otherHome = Path.Combine(home, "other-account");
            var otherReading = Path.Combine(otherHome, "Different reading");
            var otherCloud = Path.Combine(otherHome, "Library", "Mobile Documents", "com~apple~CloudDocs");
            var otherProvider = Path.Combine(otherHome, "Library", "CloudStorage", "Different provider");
            foreach (var path in new[] { otherReading, otherCloud, otherProvider }) Directory.CreateDirectory(path);
            var otherSidebar = new FinderSidebarSnapshot(new FinderSidebarItem[] { new("另一账户收藏", otherReading) },
                new FinderSidebarItem[] { new("iCloud", null), new("另一云盘", otherProvider) });
            var otherLocations = PlatformBrowserLocations.BuildMacLocations(otherSidebar, otherHome, Array.Empty<(string, string)>());
            Check(otherLocations.Select(item => item.Name).SequenceEqual(new[] { "另一账户收藏", "iCloud 云盘", "另一云盘" })
                && otherLocations.All(item => PlatformBrowserLocations.ContainsPath(otherHome, item.Path))
                && otherLocations.Single(item => item.Name == "iCloud 云盘").Path == otherCloud,
                "A different account uses its own favorites, cloud paths and volume snapshot with no previous-account entries");
            var otherFallback = PlatformBrowserLocations.BuildMacLocations(null, otherHome, Array.Empty<(string, string)>());
            Check(otherFallback.Any(item => item.Path == otherProvider) && otherFallback.Any(item => item.Path == otherHome)
                && otherFallback.All(item => PlatformBrowserLocations.ContainsPath(otherHome, item.Path)),
                "Finder fallback discovers only the supplied account's home and cloud providers");
            Check(PlatformBrowserLocations.BuildMacLocations(sidebar, home, new[] { ("/", "Startup") })
                .SequenceEqual(locations), "Switching snapshots back does not retain another account's cached layout");
            var reordered = sidebar with { Favorites = sidebar.Favorites.Take(2).Reverse().ToArray() };
            Check(PlatformBrowserLocations.BuildMacLocations(reordered, home, Array.Empty<(string, string)>())
                .Take(2).Select(item => item.Name).SequenceEqual(new[] { "第二个收藏", "自定义阅读" }),
                "Re-reading Finder settings reflects favorite reordering");
            Check(PlatformBrowserLocations.BuildMacLocations(null, home, Array.Empty<(string, string)>())
                .Any(item => item.Path == home), "Unavailable Finder integration has a usable personal-folder fallback");
        }
        finally { Directory.Delete(home, true); }
    }

    private static void CheckMacPackages(string fixture)
    {
        var area = Path.Combine(fixture, "mac-packages");
        var package = Path.Combine(area, "needle应用.app");
        Directory.CreateDirectory(Path.Combine(package, "Contents", "Resources"));
        File.WriteAllText(Path.Combine(package, "Contents", "Info.plist"),
            "<?xml version=\"1.0\"?><plist version=\"1.0\"><dict><key>CFBundlePackageType</key><string>APPL</string>" +
            "<key>CFBundleIdentifier</key><string>org.book.test-package</string></dict></plist>");
        File.WriteAllText(Path.Combine(package, "Contents", "Resources", "needle-internal.txt"), "inside package");
        File.WriteAllText(Path.Combine(area, "needle-visible.txt"), "outside package");
        var source = new LocalContentSource();
        var list = source.ListAsync(ContentLocation.Local(area), CancellationToken.None);
        Pump(list);
        var item = list.Result.Single(entry => entry.IsPackage);
        var properties = new FilePropertyReader().ReadAsync(item, CancellationToken.None);
        Pump(properties);
        Check(properties.Result.Notice is null && !properties.Result.Values.ContainsKey(PropertyField.Size)
            && !string.IsNullOrWhiteSpace(properties.Result.Values[PropertyField.Type]),
            "A package exposes its type without recursively calculating directory size");
        var icon = new PlatformSystemIconProvider().ReadAsync(item, CancellationToken.None);
        Pump(icon);
        using (var bitmap = icon.Result)
            Check(bitmap is not null, "An application package uses its native macOS icon");
        var search = new ContentSearchService().SearchAsync(ContentLocation.Local(area), "needle", CancellationToken.None);
        Pump(search, 15000);
        Check(search.Result.Items.Select(entry => entry.Name).ToHashSet().SetEquals(new[] { "needle应用.app", "needle-visible.txt" })
            && search.Result.Items.Single(entry => entry.Name.EndsWith(".app")).IsPackage,
            "Search returns matching packages as single items and excludes their Contents");
        var window = new MainWindow(new RecentFilesStore(Path.Combine(area, "recent.json")), new SortSettingsStore(Path.Combine(area, "sort.json")))
            { ShowInTaskbar = false, Opacity = 0, Position = new PixelPoint(-20000, -20000) };
        window.Show();
        try
        {
            var open = typeof(MainWindow).GetMethod("OpenDirectory", BindingFlags.NonPublic | BindingFlags.Instance,
                null, new[] { typeof(string), typeof(string) }, null)!;
            Pump((Task)open.Invoke(window, new object?[] { area, null })!);
            Layout(window);
            var grid = window.FindControl<FileGrid>("FileList")!;
            var entries = (List<FileEntry>)typeof(MainWindow).GetField("currentEntries", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(window)!;
            var packageEntry = entries.Single(entry => entry.Item.IsPackage);
            Check(!packageEntry.IsDirectory && packageEntry.Kind == "应用程序",
                "The grid presents an application as an atomic application item");
            var currentNode = (FolderNode)window.FindControl<VirtualFolderTree>("FolderTree")!.SelectedItem!;
            Pump(currentNode.LoadChildrenAsync());
            Check(currentNode.Children.All(node => node.Location.FilePath != package),
                "Application bundles cannot expand in the folder tree");
            grid.Select(packageEntry);
            var activate = typeof(MainWindow).GetMethod("OpenSelectedEntry", BindingFlags.NonPublic | BindingFlags.Instance)!;
            Pump((Task)activate.Invoke(window, null)!);
            var image = window.FindControl<Image>("PageImage")!;
            WaitUntil(() => FilePlaceholderPages.FileName(image.Source as Bitmap) == packageEntry.Name);
            Check(window.FindControl<BreadcrumbBar>("CurrentPath")!.Text == area && !window.OwnedWindows.Any(),
                "An application bundle opens as a type icon within its parent folder");
            Pump((Task)typeof(MainWindow).GetMethod("ReturnFromReading", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, null)!);
            Check(grid.SelectedEntry == packageEntry && grid.IsVisible,
                "Leaving the type icon retains the folder and application selection");
            Pump((Task)open.Invoke(window, new object?[] { Path.Combine(package, "Contents"), null })!);
            Check(window.FindControl<BreadcrumbBar>("CurrentPath")!.Text == area
                && window.FindControl<TextBlock>("StatusText")!.Text!.Contains("软件包"),
                "Direct Contents navigation is rejected without replacing the current folder");
        }
        finally { window.Close(); }
    }

    private sealed class TestWindow : IDisposable
    {
        public Window Window { get; }
        public TestWindow(Control content)
        {
            Window = new Window { Content = content, Width = 800, Height = 600,
                ShowInTaskbar = false, Opacity = 0, Position = new PixelPoint(-20000, -20000) };
            Window.Show();
        }
        public void Dispose() => Window.Close();
    }

    private static void CheckFolderTreeExpansion(string fixture)
    {
        var area = Path.Combine(fixture, "tree-expansion");
        Directory.CreateDirectory(Path.Combine(area, "empty"));
        Directory.CreateDirectory(Path.Combine(area, "nested", "leaf"));
        var window = new MainWindow(new RecentFilesStore(Path.Combine(area, "recent.json")),
            new SortSettingsStore(Path.Combine(area, "sort.json")))
            { ShowInTaskbar = false, Opacity = 0, Position = new PixelPoint(-20000, -20000) };
        window.Show();
        try
        {
            Layout(window);
            var open = typeof(MainWindow).GetMethod("OpenDirectory", BindingFlags.NonPublic | BindingFlags.Instance,
                null, new[] { typeof(string), typeof(string) }, null)!;
            Pump((Task)open.Invoke(window, new object?[] { area, null })!);
            Layout(window);
            var tree = window.FindControl<VirtualFolderTree>("FolderTree")!;
            void Expand(FolderNode node)
            {
                node.IsExpanded = true;
                WaitUntil(() => node.LoadAttempt > 0);
                Pump(node.LoadChildrenAsync());
                Layout(window);
                Check(node.HasLoaded, $"Expanding nested tree node {node.Name} starts and completes its child listing");
            }
            var parent = (FolderNode)tree.SelectedItem!;
            Expand(parent);
            var empty = parent.Children.Single(node => node.Name == "empty");
            Expand(empty);
            Check(empty.Children.Count == 0 && !empty.HasExpander,
                "An empty nested folder removes the loading placeholder and its expander");
            var nested = parent.Children.Single(node => node.Name == "nested");
            Expand(nested);
            var leaf = nested.Children.Single(node => node.Name == "leaf");
            Expand(leaf);
            Check(leaf.Children.Count == 0, "Third-level empty folders also finish loading");
            nested.IsExpanded = false;
            Layout(window);
            Expand(nested);
            Check(nested.Children.Single() == leaf, "Collapsing and reopening retains loaded children without loading placeholders");
            tree.Reveal(nested);
            Layout(window);
            var expander = tree.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.ToggleButton>()
                .Single(button => ReferenceEquals(button.DataContext, nested));
            var chevron = expander.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Path>().Single();
            Check(expander.Bounds.Width == 36 && expander.Bounds.Height >= 28
                && chevron.Width == 8 && chevron.Height == 4 && chevron.Data is not null,
                "Tree expanders use the compact outlined chevron while retaining the full-row click target and spacing");
            foreach (var theme in new[] { Avalonia.Styling.ThemeVariant.Light, Avalonia.Styling.ThemeVariant.Dark })
            {
                window.RequestedThemeVariant = theme;
                Layout(window);
                using var preview = new RenderTargetBitmap(new PixelSize((int)window.Bounds.Width, (int)window.Bounds.Height));
                window.Opacity = 1;
                try { preview.Render(window); preview.Save(Path.Combine(Path.GetTempPath(), theme == Avalonia.Styling.ThemeVariant.Light ? "LazyCat-sidebar-flat-light.png" : "LazyCat-sidebar-flat-dark.png")); }
                finally { window.Opacity = 0; }
            }
            Check(window.FindControl<Border>("FolderTreeHeader") is null && window.FindControl<Border>("PropertiesHeader") is null,
                "Flat sidebars no longer contain obsolete outer titles or header-close hit targets");
            var selectedBeforeArrow = tree.SelectedItem;
            // Offscreen transparent windows do not participate in native pointer hit testing.
            // Check the template's hit surface, then invoke the real ToggleButton click behavior.
            var arrowSurface = expander.GetVisualDescendants().OfType<Border>().Single();
            Check(arrowSurface.Background is not null && arrowSurface.Bounds.Size == expander.Bounds.Size,
                "The transparent expander hit surface fills its entire click area");
            typeof(Avalonia.Controls.Primitives.ToggleButton).GetMethod("OnClick", BindingFlags.NonPublic | BindingFlags.Instance)!
                .Invoke(expander, null);
            Layout(window);
            Check(!nested.IsExpanded && ReferenceEquals(tree.SelectedItem, selectedBeforeArrow),
                "The expander click toggles its branch without navigating or changing selection");
        }
        finally { window.Close(); }

        var hiddenPath = Path.Combine(area, ".navigation-only");
        Directory.CreateDirectory(Path.Combine(hiddenPath, "original"));
        var hiddenRoot = new FolderNode("hidden-navigation", ContentLocation.Local(area),
            new ContentSources(new LocalContentSource())) { IsExpanded = true };
        Pump(hiddenRoot.LoadChildrenAsync());
        Check(hiddenRoot.Children.All(node => node.Name != ".navigation-only"),
            "Normal tree listing does not reveal hidden folders");
        var navigateHidden = hiddenRoot.GetNavigationChildAsync(ContentLocation.Local(hiddenPath));
        Pump(navigateHidden);
        var hiddenNode = navigateHidden.GetAwaiter().GetResult();
        hiddenNode.IsExpanded = true;
        Pump(hiddenNode.LoadChildrenAsync());
        Directory.CreateDirectory(Path.Combine(hiddenPath, "fresh"));
        Pump(hiddenRoot.RefreshLoadedAsync(CancellationToken.None));
        Check(hiddenRoot.Children.Contains(hiddenNode) && hiddenNode.IsExpanded
            && hiddenNode.Children.Any(node => node.Name == "fresh"),
            "Refresh retains explicitly navigated hidden ancestors and refreshes their expanded children");
        Directory.Delete(hiddenPath, recursive: true);
        Pump(hiddenRoot.RefreshLoadedAsync(CancellationToken.None));
        Check(!hiddenRoot.Children.Contains(hiddenNode), "Refresh removes a deleted hidden navigation folder");

        var trimPath = Path.Combine(area, "budget-tree-retention");
        Directory.CreateDirectory(Path.Combine(trimPath, "child"));
        var trimNode = new FolderNode("retention", ContentLocation.Local(trimPath), new ContentSources(new LocalContentSource()));
        Pump(trimNode.LoadChildrenAsync());
        var protectedChild = trimNode.Children.Single();
        Check(!trimNode.ReleaseCollapsedChildren(protectedChild) && trimNode.Children.Contains(protectedChild),
            "Resource retreat preserves a selected descendant and its navigation identity");
        Check(trimNode.ReleaseCollapsedChildren(null) && !trimNode.HasLoaded && trimNode.Children.Single().IsPlaceholder,
            "Collapsed tree retention releases loaded descendants rather than truncating a visible list");
        Pump(trimNode.LoadChildrenAsync());
        Check(trimNode.HasLoaded && trimNode.Children.Single().Name == "child",
            "Reopening an evicted tree branch restores its complete listing");
        trimNode.IsExpanded = true;
        Check(!trimNode.ReleaseCollapsedChildren(null), "Resource retreat does not discard an expanded branch");

        var controlled = new ControlledTreeSource();
        var location = ContentLocation.Local(area);
        var retry = new FolderNode("retry", location, new ContentSources(controlled)) { IsExpanded = true };
        var failed = retry.LoadChildrenAsync();
        Check(ReferenceEquals(failed, retry.LoadChildrenAsync()) && controlled.Requests.Count == 1,
            "Repeated expansion shares a single in-flight tree listing");
        controlled.Requests[0].SetException(new IOException("temporary failure"));
        Pump(failed);
        Check(!retry.HasLoaded && retry.LoadException is IOException && retry.Children.Single().IsPlaceholder
            && retry.Children.Single().Name.Contains("重试") && retry.Children.Single().Name != "加载中…",
            "Failed tree listing replaces loading text with a retryable error");
        var recovered = retry.LoadChildrenAsync();
        controlled.Requests[1].SetResult(Array.Empty<ContentItem>()); Pump(recovered);
        Check(retry.HasLoaded && retry.Children.Count == 0 && retry.LoadException is null,
            "Retrying a failed empty folder clears its error and placeholder");
        using var cancelled = new CancellationTokenSource();
        var refresh = retry.RefreshLoadedAsync(cancelled.Token);
        cancelled.Cancel(); controlled.Requests[2].SetResult(Array.Empty<ContentItem>());
        try { Pump(refresh); throw new Exception("Tree refresh ignored cancellation"); }
        catch (OperationCanceledException) { }
        Check(!retry.HasLoaded && retry.Children.Single().Name.Contains("取消"),
            "Cancelled visible tree listing never retains a loading placeholder");
        var recoveredAfterCancel = retry.LoadChildrenAsync();
        controlled.Requests[3].SetResult(Array.Empty<ContentItem>()); Pump(recoveredAfterCancel);
        Check(retry.HasLoaded && retry.Children.Count == 0, "Tree listing can retry after a cancelled refresh");

        var stale = new FolderNode("stale", location, new ContentSources(controlled)) { IsExpanded = true };
        var old = stale.LoadChildrenAsync();
        var latest = stale.RefreshLoadedAsync(CancellationToken.None);
        var child = new ContentItem(ContentLocation.Local(Path.Combine(area, "latest")), "latest", true, null);
        controlled.Requests[5].SetResult(new[] { child }); Pump(latest);
        controlled.Requests[4].SetResult(Array.Empty<ContentItem>()); Pump(old);
        Check(stale.Children.Single().Name == "latest", "An older tree listing cannot overwrite the latest refresh");

        var collapsingSource = new ControlledTreeSource();
        var collapsing = new FolderNode("collapsing", location, new ContentSources(collapsingSource));
        using var collapseTree = new VirtualFolderTree { ItemsSource = new[] { collapsing } };
        collapseTree.ExpansionRequested += node => _ = node.LoadChildrenAsync();
        Dispatcher.UIThread.RunJobs();
        collapsing.IsExpanded = true;
        var cancelledListing = collapsing.LoadChildrenAsync();
        collapsing.IsExpanded = false;
        collapsing.IsExpanded = true;
        var replacementListing = collapsing.LoadChildrenAsync();
        Check(collapsingSource.Requests.Count == 2, "Reopening during cancellation starts a fresh tree listing");
        collapsingSource.Requests[1].SetResult(new[] { child }); Pump(replacementListing);
        collapsingSource.Requests[0].SetResult(Array.Empty<ContentItem>()); Pump(cancelledListing);
        Check(collapsing.HasLoaded && collapsing.Children.Single().Name == "latest",
            "A collapsed branch's cancelled result cannot replace the reopened branch");
    }

    private static void CheckVirtualFolderTree()
    {
        var sources = new ContentSources(new LocalContentSource());
        var root = new FolderNode("root", ContentLocation.Local(Path.GetTempPath()), sources, section: true);
        var nodes = Enumerable.Range(0, 4000).Select(i => new FolderNode($"folder-{i}",
            ContentLocation.Local(Path.Combine(Path.GetTempPath(), $"virtual-{i}")), sources)).ToArray();
        root.SetSectionChildren(nodes);
        using var tree = new VirtualFolderTree
        {
            ItemsSource = new[] { root },
            ItemTemplate = new Avalonia.Controls.Templates.FuncDataTemplate<FolderNode>((node, _) =>
                new TextBlock { Text = node?.Name, Height = 26 })
        };
        var window = new Window { Content = tree, ShowInTaskbar = false, Opacity = 0,
            Position = new PixelPoint(-20000, -20000) };
        window.Show();
        void LayoutTree() => Layout(window, 360, 1080);
        try
        {
            LayoutTree();
            var viewport = tree.GetVisualDescendants().OfType<ScrollContentPresenter>().First().Bounds.Height;
            var count = tree.GetRealizedContainers().Count();
            Console.WriteLine($"TREE STRESS data={tree.VisibleRowCount}, realized={count}, viewport={viewport}");
            Check(tree.VisibleRowCount == 4001 && count > 1 && count <= Math.Ceiling(viewport / 26) + 4,
                "Four thousand expanded tree rows realize only a viewport-sized set of controls");
            tree.SelectedItem = nodes[3500];
            tree.Reveal(nodes[3500]);
            LayoutTree();
            Check(tree.GetRealizedContainers().Any(row => ReferenceEquals(((ListBoxItem)row).Content, nodes[3500]))
                && tree.GetRealizedContainers().Count() < 100, "Deep tree reveal recycles rows and preserves selection");
            root.IsExpanded = false;
            LayoutTree();
            Check(tree.VisibleRowCount == 1 && ReferenceEquals(tree.SelectedItem, nodes[3500]),
                "Collapsing the tree releases row controls without discarding the selected node");
            root.IsExpanded = true;
            LayoutTree();
            Check(tree.VisibleRowCount == 4001 && nodes.All(node => node.LoadAttempt == 0),
                "Reopening a populated branch does not scan its descendants");
            tree.Dispose();
            Check(tree.VisibleRowCount == 0, "Closing the virtual tree releases rows and observers");
        }
        finally { window.Close(); }
    }

    private sealed class ControlledTreeSource : IContentSource
    {
        public List<TaskCompletionSource<IReadOnlyList<ContentItem>>> Requests { get; } = new();
        public bool CanHandle(ContentLocation location) => location.IsLocal;
        public Task<IReadOnlyList<ContentItem>> ListAsync(ContentLocation location, CancellationToken token, bool directoriesOnly = false)
        {
            var request = new TaskCompletionSource<IReadOnlyList<ContentItem>>();
            Requests.Add(request);
            return request.Task; // Ignore cancellation to exercise the publication guard.
        }
        public Task<Stream> OpenReadAsync(ContentLocation location, CancellationToken token) => throw new NotSupportedException();
        public ContentLocation? GetParent(ContentLocation location) => null;
    }

    private static void CheckReadingReturnPosition(string fixture)
    {
        var area = Path.Combine(fixture, "return-position");
        for (var i = 1; i <= 100; i++) Directory.CreateDirectory(Path.Combine(area, $"folder{i:000}"));
        var folder = Path.Combine(area, "folder059");
        for (var i = 1; i <= 100; i++)
            File.Copy(Path.Combine(fixture, "dimensions.bmp"), Path.Combine(folder, $"page{i:000}.bmp"));
        var recent = new RecentFilesStore(Path.Combine(area, "recent.json"));
        var sort = new SortSettingsStore(Path.Combine(area, "sort.json"));
        var thumbnails=new ThumbnailSettingsStore(Path.Combine(area,"thumbnails.json"));
        thumbnails.Save(ThumbnailSize.Large);
        var window = new MainWindow(recent, sort,thumbnailSettings:thumbnails)
            { ShowInTaskbar = false, Opacity = 0, Position = new PixelPoint(-20000, -20000) };
        window.Show();
        try
        {
            Layout(window);
            var open = typeof(MainWindow).GetMethod("OpenFilePath", BindingFlags.NonPublic | BindingFlags.Instance)!;
            var show = typeof(MainWindow).GetMethod("ShowPage", BindingFlags.NonPublic | BindingFlags.Instance)!;
            Pump((Task)open.Invoke(window, new object[] { Path.Combine(folder, "page001.bmp") })!);
            var session = (ReadingSession)typeof(MainWindow).GetField("reading", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(window)!;
            session.MoveTo(58);
            show.Invoke(window, null);
            Layout(window);
            var entriesField = typeof(MainWindow).GetField("currentEntries", BindingFlags.NonPublic | BindingFlags.Instance)!;
            var beforeReturn = entriesField.GetValue(window);
            window.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
            var grid = window.FindControl<FileGrid>("FileList")!;
            WaitUntil(() => grid.IsVisible && grid.SelectedEntry?.Name == "page059.bmp");
            Check(ReferenceEquals(beforeReturn, entriesField.GetValue(window)), "Escape reuses the directory entries without a scan or list replacement");
            Layout(window);
            bool SelectionVisible()
            {
                var scroll = grid.GetVisualDescendants().OfType<ScrollViewer>().First();
                var tile = grid.GetVisualDescendants().OfType<Border>()
                    .FirstOrDefault(border => border.DataContext == grid.SelectedEntry && border.Width == grid.SelectedEntry!.TileWidth);
                var position = tile?.TranslatePoint(default, scroll);
                return position is { } point && point.Y >= -1 && point.Y + tile!.Bounds.Height <= scroll.Viewport.Height + 1;
            }
            WaitUntil(() => SelectionVisible() && grid.IsFocused);
            Check(grid.IsVisible && grid.SelectedEntry?.Name == "page059.bmp" && SelectionVisible() && grid.IsFocused,
                "Escape reveals and focuses the 59th image after reading from the first image");
            var offset = grid.ScrollOffset;
            grid.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent,
                Key = OperatingSystem.IsMacOS() ? Key.Down : Key.Enter,
                KeyModifiers = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.None });
            beforeReturn = entriesField.GetValue(window);
            window.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
            WaitUntil(() => grid.IsVisible && grid.SelectedEntry?.Name == "page059.bmp");
            Check(ReferenceEquals(beforeReturn, entriesField.GetValue(window)), "Repeated Escape preserves the same directory entries");
            Layout(window);
            Check(Math.Abs(grid.ScrollOffset.Y - offset.Y) < 1, "Returning to an already visible image preserves the scroll offset");
            show.Invoke(window, null);
            window.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Back });
            WaitUntil(() => grid.IsVisible && grid.SelectedEntry?.Name == "page059.bmp");
            Check(window.FindControl<BreadcrumbBar>("CurrentPath")!.Text == folder && ReferenceEquals(beforeReturn, entriesField.GetValue(window)),
                "Backspace closes an image preview, keeps the same sibling list and selects the current image");
            window.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Back });
            WaitUntil(() => window.FindControl<BreadcrumbBar>("CurrentPath")!.Text == area && grid.SelectedEntry?.Name == "folder059");
            Layout(window);
            WaitUntil(()=>grid.IsVisible&&SelectionVisible()&&grid.IsFocused);
            Check(grid.IsVisible && SelectionVisible() && grid.IsFocused,
                "A second Backspace from the file list reveals the departed folder in its parent");
        }
        finally { window.Close(); }
        var restarted = new MainWindow(new RecentFilesStore(Path.Combine(area, "recent.json")), sort,thumbnailSettings:thumbnails);
        try
        {
            var session = (ReadingSession)typeof(MainWindow).GetField("reading", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(restarted)!;
            Check(session.Current is null && restarted.FindControl<FileGrid>("FileList")!.SelectedEntry is null,
                "A new window does not restore the prior reading position or selection");
        }
        finally { restarted.Close(); }
    }

    private static void CheckNavigationHistory(string fixture)
    {
        var area = Path.Combine(fixture, "navigation-history");
        var first = Path.Combine(area, "first");
        var second = Path.Combine(area, "second");
        var branch = Path.Combine(area, "branch");
        var denied = Path.Combine(area, "denied");
        foreach (var path in new[] { first, second, branch, denied }) Directory.CreateDirectory(path);
        for (var i = 0; i < 80; i++) File.WriteAllText(Path.Combine(first, $"file{i:00}.txt"), "fixture");
        var errors = new RecordingAccessErrors();
        var window = new MainWindow(new RecentFilesStore(Path.Combine(area, "recent.json")),
            new SortSettingsStore(Path.Combine(area, "sort.json")), errors, new ContentSources(new DenyingSource(denied)))
            { ShowInTaskbar = false, Opacity = 0, Position = new PixelPoint(-20000, -20000) };
        window.Show();
        try
        {
            Layout(window);
            var back = window.FindControl<Button>("BackFolderButton")!;
            var forward = window.FindControl<Button>("ForwardFolderButton")!;
            var up = window.FindControl<Button>("ParentFolderButton")!;
            Check(!back.IsEnabled && !forward.IsEnabled && !up.IsEnabled
                && window.FindControl<Button>("FolderViewButton") is null && window.FindControl<Button>("OpenSelectedButton") is null,
                "Navigation starts with disabled Back/Forward/Up and removes redundant Open/Preview buttons");
            Check(back.Content is Control && forward.Content is Control && up.Content is Control
                && window.FindControl<Grid>("NavigationBar")!.Bounds.Height <= (OperatingSystem.IsMacOS() ? 48 : 28),
                "Navigation keeps the platform toolbar height and three centered navigation controls");
            Check(new[] { back, forward, up }.All(button =>
                    button.HorizontalContentAlignment == Avalonia.Layout.HorizontalAlignment.Center
                    && button.VerticalContentAlignment == Avalonia.Layout.VerticalAlignment.Center
                    && ((Control)button.Content!).HorizontalAlignment == Avalonia.Layout.HorizontalAlignment.Center
                    && ((Control)button.Content!).VerticalAlignment == Avalonia.Layout.VerticalAlignment.Center),
                "All three navigation icons are centered horizontally and vertically");
            var open = typeof(MainWindow).GetMethod("OpenDirectory", BindingFlags.NonPublic | BindingFlags.Instance,
                null, new[] { typeof(string), typeof(string) }, null)!;
            var history = typeof(MainWindow).GetMethod("NavigateHistory", BindingFlags.NonPublic | BindingFlags.Instance)!;
            void Open(string path) => Pump((Task)open.Invoke(window, new object?[] { path, null })!);
            void Move(int direction) => Pump((Task)history.Invoke(window, new object[] { direction })!);
            List<FileEntry> Entries() => (List<FileEntry>)typeof(MainWindow).GetField("currentEntries", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(window)!;
            var grid = window.FindControl<FileGrid>("FileList")!;
            Open(first);
            Check(!back.IsEnabled && !forward.IsEnabled && up.IsEnabled, "First directory has no browsing history but can navigate to its parent");
            grid.RestoreView(new[] { Entries()[20].Location, Entries()[21].Location }, new Vector(0, 300));
            Layout(window);
            var selected = grid.SelectedEntries.Select(entry => entry.Location).ToHashSet();
            var offset = grid.ScrollOffset;
            Open(second);
            Move(-1);
            Layout(window);
            Check(window.FindControl<BreadcrumbBar>("CurrentPath")!.Text == first && forward.IsEnabled
                && grid.SelectedEntries.Select(entry => entry.Location).ToHashSet().SetEquals(selected)
                && Math.Abs(grid.ScrollOffset.Y - offset.Y) < 1,
                "Back restores the real directory, multi-selection and scroll offset");
            Move(1);
            Check(window.FindControl<BreadcrumbBar>("CurrentPath")!.Text == second && back.IsEnabled && !forward.IsEnabled,
                "Forward returns to the newer directory and respects history boundaries");
            Open(second);
            Move(-1);
            Check(window.FindControl<BreadcrumbBar>("CurrentPath")!.Text == first, "Reopening the same directory does not duplicate history");
            Open(denied);
            Check(window.FindControl<BreadcrumbBar>("CurrentPath")!.Text == first && forward.IsEnabled,
                "Failed directory navigation preserves history and the forward branch");
            Open(branch);
            Check(!forward.IsEnabled, "Opening another directory after Back discards the old forward branch");
            Directory.Delete(first, recursive: true);
            Move(-1);
            Check(window.FindControl<BreadcrumbBar>("CurrentPath")!.Text == branch && back.IsEnabled && !forward.IsEnabled,
                "An unavailable history target does not move the history cursor or replace the current view");
            var page = Path.Combine(branch, "reading.bmp");
            File.Copy(Path.Combine(fixture, "dimensions.bmp"), page);
            var openFile = typeof(MainWindow).GetMethod("OpenFilePath", BindingFlags.NonPublic | BindingFlags.Instance)!;
            Pump((Task)openFile.Invoke(window, new object[] { page })!);
            Open(second);
            Move(-1);
            var session = (ReadingSession)typeof(MainWindow).GetField("reading", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(window)!;
            Check(window.FindControl<ScrollViewer>("ImageViewer")!.IsVisible && session.Current?.Location.FilePath == page,
                "Back restores the previously reading image rather than silently changing its page");
        }
        finally { window.Close(); }
    }

    private static void CheckAccessAndDeletedDirectories(string fixture)
    {
        var area = Path.Combine(fixture, "refresh-recovery");
        var blocked = Path.Combine(area, "blocked");
        var readingFolder = Path.Combine(area, "reading");
        Directory.CreateDirectory(blocked);
        Directory.CreateDirectory(readingFolder);
        var page = Path.Combine(readingFolder, "only.bmp");
        File.Copy(Path.Combine(fixture, "dimensions.bmp"), page);
        var errors = new RecordingAccessErrors();
        var sources = new ContentSources(new DenyingSource(blocked));
        var window = new MainWindow(new RecentFilesStore(Path.Combine(area, "recent.json")),
            new SortSettingsStore(Path.Combine(area, "sort.json")), errors, sources)
            { ShowInTaskbar = false, Opacity = 0, Position = new PixelPoint(-20000, -20000) };
        window.Show();
        try
        {
            Layout(window);
            var open = typeof(MainWindow).GetMethod("OpenDirectory", BindingFlags.NonPublic | BindingFlags.Instance,
                null, new[] { typeof(string), typeof(string) }, null)!;
            var refresh = typeof(MainWindow).GetMethod("RefreshCurrentDirectory", BindingFlags.NonPublic | BindingFlags.Instance)!;
            Pump((Task)open.Invoke(window, new object?[] { area, null })!);
            var iconEntries = (List<FileEntry>)typeof(MainWindow).GetField("currentEntries", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(window)!;
            var blockedEntry = iconEntries.Single(entry => entry.Name == "blocked");
            WaitUntil(() => blockedEntry.SystemIcon is not null);
            var previousIcon = blockedEntry.SystemIcon;
            Pump((Task)open.Invoke(window, new object?[] { blocked, null })!);
            Check(errors.Locations.Single().FilePath == blocked && window.FindControl<BreadcrumbBar>("CurrentPath")!.Text == area,
                "Denied navigation calls the platform error presenter and preserves the prior directory");
            Check(ReferenceEquals(blockedEntry.SystemIcon, previousIcon),
                "Denied navigation preserves existing icons without requiring a manual refresh");
            Check(PlatformAccessErrorPresenter.Describe(ContentLocation.Local(blocked), new UnauthorizedAccessException("permission fixture")).Contains(blocked),
                "Native access error text identifies the actual target path");
            var deniedNode = new FolderNode("blocked", ContentLocation.Local(blocked), sources);
            var expand = typeof(MainWindow).GetMethod("LoadTreeNodeForUser", BindingFlags.NonPublic | BindingFlags.Instance)!;
            Pump((Task)expand.Invoke(window, new object[] { deniedNode })!);
            Check(errors.Locations.Count == 2 && deniedNode.LoadException is UnauthorizedAccessException,
                "Denied tree expansion also invokes the platform error presenter");
            Pump((Task)open.Invoke(window, new object?[] { readingFolder, page })!);
            Pump((Task)open.Invoke(window, new object?[] { blocked, null })!);
            WaitUntil(() => window.FindControl<Image>("PageImage")!.Source is not null);
            Check(errors.Locations.Count == 3 && window.FindControl<ScrollViewer>("ImageViewer")!.IsVisible
                && window.FindControl<BreadcrumbBar>("CurrentPath")!.Text == readingFolder,
                "Denied navigation during reading resumes the prior page instead of leaving a cancelled blank preview");
            WaitUntil(() => !window.FindControl<Border>("ReadingLoadingIndicator")!.IsVisible);
            Pump(window.FindControl<FilePropertiesPanel>("PropertiesPanel")!.PauseReadAsync());
            File.Delete(page);
            Pump((Task)refresh.Invoke(window, null)!);
            Check(window.FindControl<ScrollViewer>("ImageViewer")!.IsVisible,
                "Local reading defers refresh of an externally deleted file until leaving the reader");
            Pump((Task)typeof(MainWindow).GetMethod("ReturnFromReading", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, null)!);
            Check(window.FindControl<FileGrid>("FileList")!.IsVisible && !window.FindControl<ScrollViewer>("ImageViewer")!.IsVisible,
                "Leaving reading refreshes a deleted file and returns to directory browsing");
            Directory.Delete(readingFolder);
            Pump((Task)refresh.Invoke(window, null)!);
            Check(window.FindControl<BreadcrumbBar>("CurrentPath")!.Text == area,
                "Refresh of a deleted directory navigates to its nearest readable parent");
            var blockedImage = Path.Combine(area, "blocked-image.bmp");
            File.Copy(Path.Combine(fixture, "dimensions.bmp"), blockedImage);
            var openFile = typeof(MainWindow).GetMethod("OpenFilePath", BindingFlags.NonPublic | BindingFlags.Instance)!;
            Pump((Task)openFile.Invoke(window, new object[] { blockedImage })!);
            WaitUntil(() => FilePlaceholderPages.IsPlaceholder(window.FindControl<Image>("PageImage")!.Source as Bitmap));
            Check(errors.Locations.Count == 3 && window.FindControl<ScrollViewer>("ImageViewer")!.IsVisible
                && ContentDisplayIssues.Get(ContentLocation.Local(blockedImage), ContentDisplayScope.Reading) == "无访问权限。",
                "Denied image reading shows a recoverable placeholder and access reason without a modal dialog");
            Pump((Task)typeof(MainWindow).GetMethod("ReturnFromReading", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, null)!);
            var failedImageEntry = ((List<FileEntry>)typeof(MainWindow).GetField("currentEntries", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(window)!)
                .Single(entry => entry.Location.FilePath == blockedImage);
            // This source denies image decoding, while the real OS can still
            // supply its thumbnail. Either representation must recover automatically.
            WaitUntil(() => failedImageEntry.SystemIcon is not null || failedImageEntry.Thumbnail is not null);
            Check(failedImageEntry.HasSystemIcon || failedImageEntry.HasThumbnail,
                "Leaving the denied image placeholder restores its browsing preview automatically");
        }
        finally { window.Close(); }
    }

    private static void CheckSearch(string fixture)
    {
        var root = Path.Combine(fixture, "search-validation");
        var nested = Path.Combine(root, "sub");
        var deep = Path.Combine(nested, "level2", "level3");
        Directory.CreateDirectory(deep);
        File.WriteAllText(Path.Combine(deep, "needle-deep.txt"), "deep");
        Directory.CreateDirectory(nested);
        Directory.CreateDirectory(Path.Combine(root, "needle-folder"));
        File.WriteAllText(Path.Combine(root, "needle-root.txt"), "root");
        File.WriteAllText(Path.Combine(nested, "needle-root.txt"), "same name, different path");
        File.WriteAllText(Path.Combine(root, "needle's[100%].txt"), "literal name");
        File.WriteAllText(Path.Combine(root, ".hidden-needle.txt"), "hidden");
        File.WriteAllText(Path.Combine(fixture, "needle-outside.txt"), "outside scope");
        File.Copy(Path.Combine(fixture, "dimensions.bmp"), Path.Combine(root, "needle-page.bmp"));
        var service = new ContentSearchService();
        var resultTask = service.SearchAsync(ContentLocation.Local(root), "needle", CancellationToken.None);
        Pump(resultTask, 15000);
        var result = resultTask.Result;
        Check(result.Items.Count == 6 && result.Items.All(item => !item.Name.StartsWith('.') && item.Location.FilePath.StartsWith(root)),
            "System-index search plus scanning includes all nested levels while excluding hidden and out-of-scope items");
        Console.WriteLine($"System index available in fixture: {result.UsedSystemIndex}");
        using (var canceled = new CancellationTokenSource())
        {
            canceled.Cancel();
            var task = service.SearchAsync(ContentLocation.Local(root), "needle", canceled.Token);
            Pump(task.ContinueWith(_ => { }));
            Check(task.IsCanceled, "Canceled searches stop before querying the index or filesystem");
        }
        var window = new MainWindow(new RecentFilesStore(Path.Combine(root, "recent.json")), new SortSettingsStore(Path.Combine(root, "sort.json")))
            { ShowInTaskbar = false, Opacity = 0, Position = new PixelPoint(-20000, -20000) };
        window.Show();
        try
        {
            Layout(window);
            var open = typeof(MainWindow).GetMethod("OpenDirectory", BindingFlags.NonPublic | BindingFlags.Instance,
                null, new[] { typeof(string), typeof(string) }, null)!;
            Pump((Task)open.Invoke(window, new object?[] { root, null })!);
            var input = window.FindControl<TextBox>("SearchInput")!;
            Check(input.IsEnabled && window.FindControl<Button>("SearchButton") is null, "Search input is enabled without a search button");
            var clearSearch = window.FindControl<Button>("ClearSearchButton")!;
            Check(!clearSearch.IsVisible, "An empty search field hides its internal clear button");
            input.Focus();
            input.Text = "need";
            input.Text = "needle";
            WaitUntil(() => window.FindControl<TextBlock>("StatusText")!.Text?.StartsWith("搜索结果") == true, 15000);
            List<FileEntry> Entries() => (List<FileEntry>)typeof(MainWindow).GetField("currentEntries", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(window)!;
            Check(Entries().Count == 6 && Entries().All(entry => entry.ShowSearchFolder) && Entries().Any(entry => entry.Name == "needle-deep.txt"), "Automatic search uses the existing status bar and shows source folders for results at every depth");
            Check(input.IsFocused, "Automatic search keeps keyboard focus in the query input");
            Layout(window);
            var searchPointer = new Avalonia.Input.Pointer(112, PointerType.Mouse, true);
            var searchPoint = input.TranslatePoint(new Point(12, 12), window)!.Value;
            input.SelectionStart = input.SelectionEnd = 2;
            input.RaiseEvent(new PointerPressedEventArgs(input, searchPointer, window, searchPoint, 0,
                new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed), KeyModifiers.None, 1));
            input.RaiseEvent(new PointerReleasedEventArgs(input, searchPointer, window, searchPoint, 1,
                new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.LeftButtonReleased), KeyModifiers.None, MouseButton.Left));
            Check(input.SelectionStart == 0 && input.SelectionEnd == input.Text!.Length && clearSearch.IsVisible,
                "Clicking the search field after results selects the whole query and exposes its clear button");
            var searchGrid = window.FindControl<FileGrid>("FileList")!;
            searchGrid.Select(Entries().First());
            Check(window.FindControl<TextBlock>("StatusText")!.Text == "搜索结果：6 项 · 已选中 1 个项目",
                "Selecting a search result retains the result total and only adds selection count");
            searchGrid.Select(null);
            Check(window.FindControl<TextBlock>("StatusText")!.Text == "搜索结果：6 项",
                "Clearing search selection restores result totals without repeating the query");
            Layout(window);
            using (var preview = new RenderTargetBitmap(new PixelSize((int)window.ClientSize.Width, (int)window.ClientSize.Height)))
            { preview.Render((Control)window.Content!); preview.Save(Path.Combine(Path.GetTempPath(), "LazyCat-search-preview.png")); }
            File.WriteAllText(Path.Combine(root, "needle-new.txt"), "new result");
            var refresh = typeof(MainWindow).GetMethod("RefreshCurrentDirectory", BindingFlags.NonPublic | BindingFlags.Instance)!;
            Pump((Task)refresh.Invoke(window, null)!, 15000);
            Check(Entries().Count == 7 && Entries().Any(entry => entry.Name == "needle-new.txt"), "Refreshing search results reruns the current query");
            input.Text = "'s[100%]";
            // Text changes alone trigger search; no Enter event.
            WaitUntil(() => Entries().Count == 1 && Entries()[0].Name == "needle's[100%].txt", 15000);
            Check(Entries()[0].Name == "needle's[100%].txt", "Automatic search treats apostrophes, brackets and percent signs as literal name text");
            var back = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Back };
            input.RaiseEvent(back);
            Check(window.FindControl<BreadcrumbBar>("CurrentPath")!.Text == root, "Editing the search query does not navigate to a parent folder");
            var search = typeof(MainWindow).GetMethod("SearchCurrentDirectory", BindingFlags.NonPublic | BindingFlags.Instance)!;
            clearSearch.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            WaitUntil(() => Entries().Any(entry => entry.Name == "sub")
                && !(bool)typeof(MainWindow).GetField("searchView", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(window)!, 15000);
            Check(Entries().Any(entry => entry.Name == "sub") && input.IsFocused && input.Text == "" && !clearSearch.IsVisible,
                "The internal clear button restores the complete directory, hides itself and retains search focus");
            input.Text = "needle";
            Pump((Task)search.Invoke(window, null)!, 15000);
            var grid = window.FindControl<FileGrid>("FileList")!;
            grid.Select(Entries().Single(entry => entry.Name == "needle-page.bmp"));
            var activate = typeof(MainWindow).GetMethod("OpenSelectedEntry", BindingFlags.NonPublic | BindingFlags.Instance)!;
            Pump((Task)activate.Invoke(window, null)!);
            Check(window.FindControl<BreadcrumbBar>("CurrentPath")!.Text == root && window.FindControl<Border>("SearchStrip") is null,
                "Opening a search result locates its real containing folder and exits search mode");
            var session = (ReadingSession)typeof(MainWindow).GetField("reading", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(window)!;
            Check(session.Current?.Name == "needle-page.bmp" && session.Source?.FilePath == root,
                "A searched image reads from its own folder rather than an artificial search library");
        }
        finally { window.Close(); }

        var controlled = new ControlledSearch();
        var pendingWindow = new MainWindow(new RecentFilesStore(Path.Combine(root, "pending-recent.json")),
            new SortSettingsStore(Path.Combine(root, "pending-sort.json")), searches: controlled)
            { ShowInTaskbar = false, Opacity = 0, Position = new PixelPoint(-20000, -20000) };
        pendingWindow.Show();
        try
        {
            Layout(pendingWindow);
            var open = typeof(MainWindow).GetMethod("OpenDirectory", BindingFlags.NonPublic | BindingFlags.Instance,
                null, new[] { typeof(string), typeof(string) }, null)!;
            Pump((Task)open.Invoke(pendingWindow, new object?[] { root, null })!);
            var input = pendingWindow.FindControl<TextBox>("SearchInput")!;
            var search = typeof(MainWindow).GetMethod("SearchCurrentDirectory", BindingFlags.NonPublic | BindingFlags.Instance)!;
            input.Text = "a";
            input.Text = "auto";
            WaitUntil(() => controlled.Tokens.ContainsKey("auto"));
            Check(!controlled.Tokens.ContainsKey("a"), "Rapid text edits debounce into one automatic search for the final query");
            controlled.Complete("auto", Path.Combine(root, "needle-new.txt"));
            WaitUntil(() => pendingWindow.FindControl<TextBlock>("StatusText")!.Text?.StartsWith("搜索结果") == true);
            input.Text = "old";
            var oldTask = (Task)search.Invoke(pendingWindow, null)!;
            input.Text = "new";
            var newTask = (Task)search.Invoke(pendingWindow, null)!;
            controlled.Complete("new", Path.Combine(root, "needle-new.txt"));
            Pump(newTask);
            controlled.Complete("old", Path.Combine(root, "needle-root.txt"));
            Pump(oldTask);
            var entries = (List<FileEntry>)typeof(MainWindow).GetField("currentEntries", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(pendingWindow)!;
            Check(controlled.Tokens["old"].IsCancellationRequested && entries.Single().Name == "needle-new.txt",
                "A newer search cancels the prior request and rejects its late results");
            input.Text = "cancel";
            var cancelTask = (Task)search.Invoke(pendingWindow, null)!;
            Pump((Task)open.Invoke(pendingWindow, new object?[] { nested, null })!);
            controlled.Complete("cancel", Path.Combine(root, "needle-root.txt"));
            Pump(cancelTask);
            entries = (List<FileEntry>)typeof(MainWindow).GetField("currentEntries", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(pendingWindow)!;
            Check(controlled.Tokens["cancel"].IsCancellationRequested && pendingWindow.FindControl<BreadcrumbBar>("CurrentPath")!.Text == nested && entries.Any(entry => entry.Name == "needle-root.txt") && entries.All(entry => entry.Name != "needle-new.txt"),
                "Leaving the current folder cancels search and rejects late results without changing the new folder");
        }
        finally { pendingWindow.Close(); }
    }

    private sealed class ControlledSearch : IContentSearchService
    {
        private readonly Dictionary<string, TaskCompletionSource<SearchResult>> requests = new();
        public Dictionary<string, CancellationToken> Tokens { get; } = new();
        public Task<SearchResult> SearchAsync(ContentLocation root, string text, CancellationToken token, IProgress<int>? progress = null)
        { Tokens[text] = token; return (requests[text] = new(TaskCreationOptions.RunContinuationsAsynchronously)).Task; }
        public void Complete(string query, string path) => requests[query].SetResult(new(
            new[] { new ContentItem(ContentLocation.Local(path), Path.GetFileName(path), false, 0) }, 0, false, false));
    }

    private sealed class RecordingAccessErrors : IAccessErrorPresenter
    {
        public List<ContentLocation> Locations { get; } = new();
        public Task ShowAsync(Window owner, ContentLocation location, Exception error)
        { Locations.Add(location); return Task.CompletedTask; }
    }

    private sealed class DenyingSource(string denied) : IContentSource
    {
        private readonly LocalContentSource local = new();
        public bool CanHandle(ContentLocation location) => local.CanHandle(location);
        public Task<IReadOnlyList<ContentItem>> ListAsync(ContentLocation location, CancellationToken token, bool directoriesOnly = false) =>
            FileOrdering.PathComparer.Equals(location.FilePath, denied)
                ? Task.FromException<IReadOnlyList<ContentItem>>(new UnauthorizedAccessException("Permission fixture"))
                : local.ListAsync(location, token, directoriesOnly);
        public Task<Stream> OpenReadAsync(ContentLocation location, CancellationToken token) => Path.GetFileName(location.FilePath) == "blocked-image.bmp"
            ? Task.FromException<Stream>(new UnauthorizedAccessException("Image permission fixture")) : local.OpenReadAsync(location, token);
        public ContentLocation? GetParent(ContentLocation location) => local.GetParent(location);
    }

    private static void WritePropertyFixtures(string fixture)
    {
        using (var writer = new BinaryWriter(File.Create(Path.Combine(fixture, "dimensions.bmp"))))
        {
            writer.Write((ushort)0x4d42); writer.Write(78); writer.Write(0); writer.Write(54);
            writer.Write(40); writer.Write(2); writer.Write(3); writer.Write((ushort)1); writer.Write((ushort)24);
            writer.Write(0); writer.Write(24); writer.Write(3780); writer.Write(3780); writer.Write(0); writer.Write(0);
            writer.Write(new byte[24]);
        }
        File.Copy(Path.Combine(fixture, "dimensions.bmp"), Path.Combine(fixture, "next.bmp"));
        var noDpi = File.ReadAllBytes(Path.Combine(fixture, "dimensions.bmp"));
        Array.Clear(noDpi, 38, 8);
        File.WriteAllBytes(Path.Combine(fixture, "zero-dpi.bmp"), noDpi);
        var dpi72 = File.ReadAllBytes(Path.Combine(fixture, "dimensions.bmp"));
        BitConverter.GetBytes(2835).CopyTo(dpi72, 38);
        BitConverter.GetBytes(5669).CopyTo(dpi72, 42);
        File.WriteAllBytes(Path.Combine(fixture, "different-dpi.bmp"), dpi72);
        // Minimal JPEG with a real JFIF inches unit and independent horizontal/vertical densities.
        Directory.CreateDirectory(Path.Combine(fixture, "metadata"));
        File.WriteAllBytes(Path.Combine(fixture, "metadata", "jfif-dpi.jpg"), new byte[]
        { 0xff, 0xd8, 0xff, 0xe0, 0, 16, 74, 70, 73, 70, 0, 1, 1, 1, 0, 72, 0, 144, 0, 0, 0xff, 0xd9 });
        using (var writer = new BinaryWriter(File.Create(Path.Combine(fixture, "audio.wav"))))
        {
            writer.Write("RIFF"u8); writer.Write(16036); writer.Write("WAVEfmt "u8); writer.Write(16);
            writer.Write((ushort)1); writer.Write((ushort)1); writer.Write(8000); writer.Write(16000);
            writer.Write((ushort)2); writer.Write((ushort)16); writer.Write("data"u8); writer.Write(16000); writer.Write(new byte[16000]);
        }
        byte[] Buffer(Action<BinaryWriter> write)
        {
            using var buffer = new MemoryStream(); using var writer = new BinaryWriter(buffer);
            write(writer); return buffer.ToArray();
        }
        byte[] Chunk(string name, byte[] body) => Buffer(writer =>
        { writer.Write(System.Text.Encoding.ASCII.GetBytes(name)); writer.Write(body.Length); writer.Write(body); if (body.Length % 2 != 0) writer.Write((byte)0); });
        var aviHeader = Buffer(writer =>
        {
            writer.Write(100000); writer.Write(0); writer.Write(0); writer.Write(0); writer.Write(10); writer.Write(0);
            writer.Write(1); writer.Write(0); writer.Write(320); writer.Write(240); writer.Write(new byte[16]);
        });
        var streamHeader = Buffer(writer =>
        {
            writer.Write("vidsMJPG"u8); writer.Write(0); writer.Write(0); writer.Write(0); writer.Write(1); writer.Write(10);
            writer.Write(0); writer.Write(10); writer.Write(0); writer.Write(0); writer.Write(0);
            writer.Write((short)0); writer.Write((short)0); writer.Write((short)320); writer.Write((short)240);
        });
        var streamFormat = Buffer(writer =>
        {
            writer.Write(40); writer.Write(320); writer.Write(240); writer.Write((ushort)1); writer.Write((ushort)24);
            writer.Write("MJPG"u8); writer.Write(230400); writer.Write(new byte[16]);
        });
        var streams = Chunk("LIST", Buffer(writer => { writer.Write("strl"u8); writer.Write(Chunk("strh", streamHeader)); writer.Write(Chunk("strf", streamFormat)); }));
        var headers = Chunk("LIST", Buffer(writer => { writer.Write("hdrl"u8); writer.Write(Chunk("avih", aviHeader)); writer.Write(streams); }));
        File.WriteAllBytes(Path.Combine(fixture, "video.avi"), Chunk("RIFF", Buffer(writer =>
        { writer.Write("AVI "u8); writer.Write(headers); writer.Write(Chunk("LIST", "movi"u8.ToArray())); })));
    }

    private static void CheckFileProperties(string fixture)
    {
        var reader = new FilePropertyReader();
        ContentItem Item(string name) => new(ContentLocation.Local(Path.Combine(fixture, name)), name, false, null);
        var folderPath = Path.Combine(fixture, "folder-size");
        Directory.CreateDirectory(Path.Combine(folderPath, "nested"));
        File.WriteAllBytes(Path.Combine(folderPath, "a.bin"), new byte[10]);
        File.WriteAllBytes(Path.Combine(folderPath, "nested", "b.bin"), new byte[25]);
        File.WriteAllBytes(Path.Combine(folderPath, "nested", ".hidden"), new byte[3]);
        var folderItem = new ContentItem(ContentLocation.Local(folderPath), "folder-size", true, null);
        var folder = reader.ReadAsync(folderItem, CancellationToken.None).GetAwaiter().GetResult();
        Check(!folder.Values.ContainsKey(PropertyField.Size)
            && folder.Values.ContainsKey(PropertyField.Created), "Folder properties keep basic metadata without size statistics");
        var emptyFolder = reader.ReadAsync(new(ContentLocation.Local(Path.Combine(fixture, "empty")), "empty", true, null), CancellationToken.None).GetAwaiter().GetResult();
        Check(!emptyFolder.Values.ContainsKey(PropertyField.Size), "Empty folders do not report a synthetic zero size");
        var sizedNative = new FilePropertyReader(new FixedSystemProperties(new Dictionary<PropertyField, string>
            { [PropertyField.Size] = "999" }));
        foreach (var directory in new[] { folderItem with { Size = 123 }, folderItem with { IsDirectory = false, IsPackage = true },
            folderItem with { Location = new ContentLocation("unused.zip", "folder"), Size = 123 },
            folderItem with { Location = ContentLocation.Local(Path.GetPathRoot(fixture)!), Name = "disk" } })
        {
            var metadata = sizedNative.ReadAsync(directory, CancellationToken.None).GetAwaiter().GetResult();
            Check(!metadata.Values.ContainsKey(PropertyField.Size),
                "Folders, virtual folders, packages and disk roots never record size, including native or supplied values");
        }
        var image = reader.ReadAsync(Item("dimensions.bmp"), CancellationToken.None).GetAwaiter().GetResult();
        var imageRows = PropertyFields.Rows(image);
        Check(!imageRows.Any(row => row.Field is PropertyField.AlbumId
            or PropertyField.Duration or PropertyField.Album or PropertyField.Artist),
            "Image properties hide absent media-only fields");
        Check(PropertyFields.All.Select(field => field.Label).SequenceEqual(new[]
        {
            "名称", "类型", "大小", "创建日期", "像素尺寸", "DPI", "时长", "唱片集", "唱片集 ID", "艺术家"
        }), "The property inspector exposes the requested fields in order");
        Check(PropertyFields.Rows(folder).All(row => row.Label != "修改日期"),
            "Folder properties omit the modification date");
        CheckPageDecodeWorkload(Path.Combine(fixture, "dimensions.bmp"));
        Check(image.Values[PropertyField.PixelDimensions] == "2 × 3 像素" && image.Values[PropertyField.Resolution].StartsWith("96.01"),
            "Image properties read real dimensions and recorded DPI without decoding pixels");
        Check(image.Values[PropertyField.Size] == "78 字节"
            && image.Values.ContainsKey(PropertyField.Created),
            "Basic file size and creation date are available");
        var missingDpi = reader.ReadAsync(Item("zero-dpi.bmp"), CancellationToken.None).GetAwaiter().GetResult();
        if (OperatingSystem.IsWindows())
        {
            CheckWindowsResolution(fixture, missingDpi.Values[PropertyField.Resolution]);
            Check(WindowsImageProperties.ReadResolution(Path.Combine(fixture, "absent.jpg"), CancellationToken.None) is null,
                "Unavailable Windows image properties safely return no resolution");
        }
        else Check(string.IsNullOrEmpty(missingDpi.Values[PropertyField.Resolution]), "Absent image DPI is never replaced with an invented default");
        var fallbackReader = new FilePropertyReader(new FixedSystemProperties(new Dictionary<PropertyField, string>()));
        var differentDpi = fallbackReader.ReadAsync(Item("different-dpi.bmp"), CancellationToken.None).GetAwaiter().GetResult();
        Check(differentDpi.Values[PropertyField.Resolution] == "72.01 × 143.99 DPI",
            "Recorded horizontal and vertical DPI are read separately without a system override");
        var jfifDpi = fallbackReader.ReadAsync(Item(Path.Combine("metadata", "jfif-dpi.jpg")), CancellationToken.None).GetAwaiter().GetResult();
        Check(jfifDpi.Values[PropertyField.Resolution] == "72 × 144 DPI", "JPEG JFIF densities retain their real inches unit");
        Check(File.ReadAllBytes(Path.Combine(fixture, "zero-dpi.bmp")).Skip(38).Take(8).All(b => b == 0),
            "System resolution fallback never writes DPI into the image");
        var audio = reader.ReadAsync(Item("audio.wav"), CancellationToken.None).GetAwaiter().GetResult();
        Check(audio.Values[PropertyField.Duration] == "00:00:01.000", "Audio properties report duration");
        var video = reader.ReadAsync(Item("video.avi"), CancellationToken.None).GetAwaiter().GetResult();
        Check(video.Values[PropertyField.Duration] == "00:00:01.000" && video.Values[PropertyField.PixelDimensions] == "320 × 240 像素",
            "Video headers report duration and pixel dimensions");
        var archivePath = Path.Combine(fixture, "book.cbz");
        using (var archive = System.IO.Compression.ZipFile.Open(archivePath, System.IO.Compression.ZipArchiveMode.Create)) archive.CreateEntry("empty");
        var archiveProperties = fallbackReader.ReadAsync(Item("book.cbz"), CancellationToken.None).GetAwaiter().GetResult();
        Check(archiveProperties.Values[PropertyField.Type].Contains("压缩包") && archiveProperties.Values.ContainsKey(PropertyField.Size),
            "Archive properties describe the archive file without extracting content");
        var nativeValues = new Dictionary<PropertyField, string>
        {
            [PropertyField.Type] = "系统文件类型", [PropertyField.Album] = "系统唱片集",
            [PropertyField.AlbumId] = "system-album-id", [PropertyField.Artist] = "系统艺术家",
            [PropertyField.Duration] = "00:00:02.000", [PropertyField.Resolution] = "72 × 72 DPI（系统属性）"
        };
        var priority = new FilePropertyReader(new FixedSystemProperties(nativeValues)).ReadAsync(Item("audio.wav"), CancellationToken.None).GetAwaiter().GetResult();
        Check(nativeValues.All(pair => priority.Values[pair.Key] == pair.Value), "Native system metadata wins over file-parser values");
        var kindleReader = new FilePropertyReader(new FixedSystemProperties(new Dictionary<PropertyField, string>
            { [PropertyField.Type] = "jxd.ireadnote.osupts" }));
        foreach (var format in new[] { "mobi", "azw3" })
        {
            var name = $"sample.{format}";
            File.WriteAllBytes(Path.Combine(fixture, name), []);
            var kindle = kindleReader.ReadAsync(Item(name), CancellationToken.None).GetAwaiter().GetResult();
            Check(kindle.Values[PropertyField.Type] == $"{format.ToUpperInvariant()} · 电子书",
                $"The inspector identifies {format} even when the system reports an application association");
        }
        var taggedPath = Path.Combine(fixture, "metadata", "tagged.wav");
        File.Copy(Path.Combine(fixture, "audio.wav"), taggedPath);
        using (var tagged = TagLib.File.Create(taggedPath))
        {
            tagged.Tag.Album = "测试唱片集"; tagged.Tag.Performers = new[] { "艺术家甲", "艺术家乙" };
            tagged.Tag.MusicBrainzReleaseId = "12345678-1234-1234-1234-123456789abc";
            tagged.Save();
        }
        var originalBytes = File.ReadAllBytes(taggedPath);
        var taggedValues = fallbackReader.ReadAsync(Item(Path.Combine("metadata", "tagged.wav")), CancellationToken.None).GetAwaiter().GetResult().Values;
        Check(taggedValues[PropertyField.Album] == "测试唱片集" && taggedValues[PropertyField.Artist] == "艺术家甲; 艺术家乙"
            && taggedValues[PropertyField.AlbumId].StartsWith("12345678-1234"), "Missing system music metadata falls back to embedded album, artists and a labeled MusicBrainz release ID");
        Check(File.ReadAllBytes(taggedPath).SequenceEqual(originalBytes), "Metadata reading leaves embedded music tags unchanged");
        var exifPath = Path.Combine(fixture, "metadata", "exif.tif");
        using (var writer = new BinaryWriter(File.Create(exifPath)))
        {
            writer.Write((ushort)0x4949); writer.Write((ushort)42); writer.Write(8u); writer.Write((ushort)4);
            foreach (var (tag, value) in new[] { (256, 2u), (257, 3u) })
            { writer.Write((ushort)tag); writer.Write((ushort)4); writer.Write(1u); writer.Write(value); }
            writer.Write((ushort)271); writer.Write((ushort)2); writer.Write(7u); writer.Write(62u);
            writer.Write((ushort)274); writer.Write((ushort)3); writer.Write(1u); writer.Write(6u); writer.Write(0u);
            writer.Write("Camera\0"u8);
        }
        var exif = fallbackReader.ReadAsync(Item(Path.Combine("metadata", "exif.tif")), CancellationToken.None).GetAwaiter().GetResult();
        Check(exif.Exif?.Contains(new("相机厂商", "Camera")) == true && exif.Exif.Contains(new("图像方向", "顺时针旋转 90°"))
            && exif.Values[PropertyField.PixelDimensions] == "2 × 3 像素",
            "Embedded EXIF is localized as separate field and value entries without decoding image pixels");
        using (var exifPanel = new FilePropertiesPanel(new FilePropertyReader(new FixedSystemProperties(
            new Dictionary<PropertyField, string>
            {
                [PropertyField.PixelDimensions] = "2 × 3 像素",
                [PropertyField.Resolution] = "72 × 72 DPI"
            }, [new("相机型号", "Native summary")]))))
        using (var exifOwner = new TestWindow(exifPanel))
        {
            Pump(exifPanel.SelectAsync(Item(Path.Combine("metadata", "exif.tif"))));
            var button = exifPanel.FindControl<Button>("ExifButton")!;
            Check(button.IsVisible && button.Content as string == "EXIF 明细" && button.FontSize == 11 && button.BorderThickness == new Thickness(0),
                "EXIF metadata enables a compact borderless details button");
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            WaitUntil(() => exifOwner.Window.OwnedWindows.Any());
            var dialog = exifOwner.Window.OwnedWindows.Single();
            var entries = dialog.FindControl<ItemsControl>("ExifRows")!.Items.OfType<ExifEntry>().ToArray();
            Check(dialog.Title!.EndsWith("exif.tif", StringComparison.Ordinal) && dialog.Width <= 420
                && entries.Contains(new("相机厂商", "Camera")) && !entries.Contains(new("相机型号", "Native summary")),
                "Clicking EXIF opens a compact table with Chinese field names and embedded detail before the native summary");
            dialog.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape });
            WaitUntil(() => !dialog.IsVisible);
        }
        using (var plainPanel = new FilePropertiesPanel(fallbackReader))
        {
            Pump(plainPanel.SelectAsync(Item("dimensions.bmp")));
            Check(!plainPanel.FindControl<Button>("ExifButton")!.IsVisible, "An image without EXIF hides the details button");
        }
        var broken = reader.ReadAsync(Item("sample-missing.mp4"), CancellationToken.None).GetAwaiter().GetResult();
        Check(broken.Notice == "文件找不到。", "Missing selected files display a recoverable notice");
        File.WriteAllText(Path.Combine(fixture, "broken.mp4"), "not video");
        broken = reader.ReadAsync(Item("broken.mp4"), CancellationToken.None).GetAwaiter().GetResult();
        Check(broken.Notice is not null && broken.Values.ContainsKey(PropertyField.Size),
            "Broken media retain basic properties with an explicit metadata failure notice");
        using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
        try { reader.ReadAsync(Item("audio.wav"), cancellation.Token).GetAwaiter().GetResult(); throw new Exception("Metadata ignored cancellation"); }
        catch (OperationCanceledException) { Check(true, "Cancelled metadata requests do not start reading"); }

        var controlled = new ControlledProperties();
        var panel = new FilePropertiesPanel(controlled);
        using var owner = new TestWindow(panel);
        var first = panel.SelectAsync(Item("first"));
        var second = panel.SelectAsync(Item("second"));
        controlled.Complete("second"); Pump(second);
        controlled.Complete("first"); Pump(first);
        var propertyRows = panel.FindControl<ItemsControl>("PropertyRows")!;
        Check(propertyRows.Items.OfType<PropertyRow>().Single(row => row.Field == PropertyField.Name).Value == "second"
            && propertyRows.Items.Count == 1, "Available property rows reject late selection results and hide missing values");
        panel.IsVisible = false;
        Pump(panel.SelectAsync(Item("hidden")));
        Check(!controlled.Requests.ContainsKey("hidden"), "Hidden properties defer metadata loading");
        panel.IsVisible = true;
        controlled.Complete("hidden");
        WaitUntil(() => propertyRows.Items.OfType<PropertyRow>().Any(row => row.Field == PropertyField.Name && row.Value == "hidden"));
        var late = panel.SelectAsync(Item("disposed"));
        panel.Dispose(); controlled.Complete("disposed"); Pump(late);
        Check(propertyRows.Items.Count == 0, "Disposed property panels reject late results");

        var directoryReader = new ControlledProperties();
        using var directoryPanel = new FilePropertiesPanel(directoryReader);
        var folderSelection = directoryPanel.SelectAsync(folderItem);
        Check(directoryReader.Requests.ContainsKey(folderItem.Name), "Folder basic properties load without waiting for cover statistics");
        directoryPanel.IsVisible = false;
        Check(directoryReader.Tokens[folderItem.Name].IsCancellationRequested, "Hiding properties cancels active directory metadata reads");
        directoryReader.Complete(folderItem.Name); Pump(folderSelection);
        Check(directoryPanel.FindControl<ItemsControl>("PropertyRows")!.Items.Count == 0, "Hidden properties reject late directory results");
        Pump(directoryPanel.SelectAsync(folderItem));
        directoryPanel.IsVisible = true;
        directoryReader.Complete(folderItem.Name);
        WaitUntil(() => directoryPanel.FindControl<ItemsControl>("PropertyRows")!.Items.Count == 1);
        Check(true, "Showing properties resumes only basic directory metadata");
    }

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    private static void CheckWindowsResolution(string fixture, string displayed)
    {
        // Independent Explorer automation API verifies our native IPropertyStore interop.
        dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application")!)!;
        dynamic folder = shell.NameSpace(fixture);
        dynamic file = folder.ParseName("zero-dpi.bmp");
        try
        {
            object x = file.ExtendedProperty("System.Image.HorizontalResolution");
            object y = file.ExtendedProperty("System.Image.VerticalResolution");
            var expected = new ImageResolution(Convert.ToDouble(x), Convert.ToDouble(y));
            Check(expected.Horizontal > 0 && expected.Vertical > 0,
                "Windows exposes a resolution for an image with no recorded BMP density");
            Check(displayed == expected.Display + "（系统属性）",
                "Missing file DPI falls back to the same horizontal and vertical values as Explorer, with a source label");
        }
        finally
        {
            System.Runtime.InteropServices.Marshal.ReleaseComObject(file);
            System.Runtime.InteropServices.Marshal.ReleaseComObject(folder);
            System.Runtime.InteropServices.Marshal.ReleaseComObject(shell);
        }
    }

    private static void CheckPageDecodeWorkload(string imagePath)
    {
        var source = new DelayedPageSource(imagePath);
        var decoder = new ImagePageDecoder(new ContentSources(source));
        var location = ContentLocation.Local(imagePath);
        using var firstCancellation = new CancellationTokenSource();
        using var obsoleteCancellation = new CancellationTokenSource();
        var first = decoder.DecodeAsync(location, firstCancellation.Token);
        WaitUntil(() => source.Started == 1);
        var obsolete = decoder.DecodeAsync(location, obsoleteCancellation.Token);
        var latest = decoder.DecodeAsync(location, CancellationToken.None);
        Pump(Task.Delay(60));
        Check(source.Started == 1, "Rapid page turns keep only one image read/decode active");
        obsoleteCancellation.Cancel();
        try { Pump(obsolete); throw new Exception("Queued image ignored cancellation"); }
        catch (OperationCanceledException) { Check(source.Started == 1, "Cancelled queued pages never open their image streams"); }
        firstCancellation.Cancel();
        source.Release.SetResult(true);
        try { Pump(first); throw new Exception("Obsolete image ignored cancellation"); }
        catch (OperationCanceledException) { }
        Pump(latest);
        using var bitmap = latest.GetAwaiter().GetResult();
        Check(source.Started == 2 && bitmap.PixelSize == new PixelSize(2, 3),
            "The latest page loads after an obsolete noninterruptible read releases the decoder");
    }

    private sealed class DelayedPageSource(string imagePath) : IContentSource
    {
        private int started;
        public int Started => Volatile.Read(ref started);
        public TaskCompletionSource<bool> Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool CanHandle(ContentLocation location) => true;
        public ContentLocation? GetParent(ContentLocation location) => null;
        public Task<IReadOnlyList<ContentItem>> ListAsync(ContentLocation location, CancellationToken token, bool directoriesOnly = false)
            => Task.FromResult<IReadOnlyList<ContentItem>>(Array.Empty<ContentItem>());
        public async Task<Stream> OpenReadAsync(ContentLocation location, CancellationToken token)
        {
            Interlocked.Increment(ref started);
            await Release.Task; // Simulate an OS read which cannot immediately be cancelled.
            return File.OpenRead(imagePath);
        }
    }

    private sealed class HoldingSystemProperties : ISystemFileProperties
    {
        private int calls;
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public NativeFileProperties Read(string path, CancellationToken token)
        {
            if (Interlocked.Increment(ref calls) == 1)
            {
                using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                Started.TrySetResult();
                Release.Task.GetAwaiter().GetResult(); // Model a native handler that cannot abort on cancellation.
            }
            token.ThrowIfCancellationRequested();
            return new(new Dictionary<PropertyField, string>());
        }
    }
    private sealed class FixedSystemProperties(IReadOnlyDictionary<PropertyField, string> values, IReadOnlyList<ExifEntry>? exif = null) : ISystemFileProperties
    {
        public NativeFileProperties Read(string path, CancellationToken token)
        { token.ThrowIfCancellationRequested(); return new(values, exif); }
    }

    private sealed class ControlledProperties : IFilePropertyReader
    {
        public Dictionary<string, TaskCompletionSource<FilePropertySnapshot>> Requests { get; } = new();
        public Dictionary<string, CancellationToken> Tokens { get; } = new();
        private readonly Dictionary<string, ContentItem> items = new();
        public Task<FilePropertySnapshot> ReadAsync(ContentItem item, CancellationToken token)
        {
            Tokens[item.Name] = token;
            items[item.Name] = item;
            var completion = new TaskCompletionSource<FilePropertySnapshot>(); Requests[item.Name] = completion;
            return completion.Task; // Deliberately ignores cancellation to verify the UI result guard.
        }
        public void Complete(string name) => Requests[name].SetResult(new(items[name],
            new Dictionary<PropertyField, string> { [PropertyField.Name] = name }));
    }

    private static void Layout(Control control, double width = 800, double height = 600)
    {
        for (var i = 0; i < 4; i++)
        {
            control.Measure(new Size(width, height));
            control.Arrange(new Rect(0, 0, width, height));
            Dispatcher.UIThread.RunJobs();
            foreach (var grid in control.GetVisualDescendants().Prepend(control).OfType<FileGrid>())
                AwaitGrid(grid);
        }
    }

    private static void CheckRealizedTiles(ListBox list)
    {
        var displayed = new List<FileEntry?>();
        foreach (var container in list.GetRealizedContainers().OfType<ListBoxItem>())
        {
            if (!list.Items.Contains(container.Content)) throw new Exception("A realized row still belongs to an old grid layout.");
            var expected = ((FileGridRow)container.Content!).Entries;
            var tiles = container.GetVisualDescendants().OfType<Border>()
                .Where(border => border.Width == 206).ToArray();
            var actual = tiles.Select(tile => tile.DataContext as FileEntry).ToArray();
            if (!actual.SequenceEqual(expected)) throw new Exception(
                $"Recycled row tiles differ: expected {string.Join(',', expected.Select(e => e.Name))}; actual {string.Join(',', actual.Select(e => e?.Name))}");
            foreach (var tile in tiles)
            {
                var label = tile.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Classes.Contains("file-name"));
                if (label.Text != ((FileEntry)tile.DataContext!).Name) throw new Exception("A tile retains an old filename binding.");
            }
            displayed.AddRange(actual);
        }
        if (displayed.Distinct().Count() != displayed.Count) throw new Exception("The same file is displayed in multiple tiles.");
    }

    private static void CheckPlatformFileLocations(string fixture)
    {
        var launcher = new PlatformFileLauncher();
        var missing = launcher.RevealAsync(ContentLocation.Local(Path.Combine(fixture, "missing-native-location.txt")));
        Pump(missing.ContinueWith(_ => { }));
        Check(missing.Exception?.GetBaseException() is IOException,
            "Missing native reveal targets report an error before launching a system file viewer");
        var archiveMember = launcher.RevealAsync(new ContentLocation(Path.Combine(fixture, "archive.zip"), "member.txt"));
        Pump(archiveMember.ContinueWith(_ => { }));
        Check(archiveMember.Exception?.GetBaseException() is NotSupportedException,
            "Archive member locations are never passed to a local system application");
        if (!OperatingSystem.IsWindows()) return;
        var native = typeof(PlatformFileLauncher).GetNestedType("WindowsReveal", BindingFlags.NonPublic)!;
        var init = native.GetMethod("CoInitializeEx", BindingFlags.NonPublic | BindingFlags.Static)!;
        var finish = native.GetMethod("CoUninitialize", BindingFlags.NonPublic | BindingFlags.Static)!;
        var parse = native.GetMethod("SHParseDisplayName", BindingFlags.NonPublic | BindingFlags.Static)!;
        var initialized = (int)init.Invoke(null, new object[] { IntPtr.Zero, 2u })!;
        try
        {
            foreach (var name in new[] { "中文, 空格 & '🙂.txt", "括号 (test) [1].txt", "folder, 中文" })
            {
                var path = Path.Combine(fixture, name);
                if (name.EndsWith(".txt")) File.WriteAllText(path, "fixture");
                else Directory.CreateDirectory(path);
                object?[] args = { path, IntPtr.Zero, IntPtr.Zero, 0u, 0u };
                var result = (int)parse.Invoke(null, args)!;
                var item = (IntPtr)args[2]!;
                try
                {
                    var output = new System.Text.StringBuilder(32768);
                    Check(result >= 0 && item != IntPtr.Zero && SHGetPathFromIDListEx(item, output, (uint)output.Capacity, 0)
                        && FileOrdering.PathComparer.Equals(path, output.ToString()),
                        "Shell item paths round-trip Unicode, commas and spaces without command-line interpretation");
                }
                finally { if (item != IntPtr.Zero) System.Runtime.InteropServices.Marshal.FreeCoTaskMem(item); }
            }
        }
        finally { if (initialized >= 0) finish.Invoke(null, null); }
    }

    [System.Runtime.InteropServices.DllImport("shell32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, ExactSpelling = true)]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool SHGetPathFromIDListEx(IntPtr item, System.Text.StringBuilder path, uint capacity, uint flags);

    private static void CheckSystemIcons(string fixture)
    {
        var icons = new PlatformSystemIconProvider();
        var sources = new ContentSources(new LocalContentSource());
        using var loader = new VisibleThumbnailLoader(new ThumbnailService(sources), icons);
        using var document = new FileEntry(new(ContentLocation.Local(Path.Combine(fixture, "notes.txt")), "notes.txt", false, null));
        using var damaged = new FileEntry(new(ContentLocation.Local(Path.Combine(fixture, "多层目录", "含 空格", "阅读目录", "sample.png")), "sample.png", false, null));
        using var picture = new FileEntry(new(ContentLocation.Local(Path.Combine(fixture, "dimensions.bmp")), "dimensions.bmp", false, null));
        using var folder = new FileEntry(new(ContentLocation.Local(Path.Combine(fixture, "empty")), "empty", true, null));
        if (OperatingSystem.IsWindows() || OperatingSystem.IsMacOS())
        {
            loader.SetVisible(new[] { document, damaged, folder, picture });
            WaitUntil(() => document.HasSystemIcon && damaged.HasSystemIcon && folder.HasSystemIcon && picture.HasThumbnail);
            Check(!document.ShowFileIcon && !damaged.ShowFileIcon && !folder.ShowFolderIcon,
                "Documents, broken images and uncovered folders display native icons instead of placeholders");
            Check(!picture.HasSystemIcon, "Readable image thumbnails take priority over system icons");
            if (OperatingSystem.IsWindows())
                Check(folder.SystemIcon!.PixelSize.Width >= 128, "Windows folder artwork uses a high-resolution Shell icon");
            loader.Clear();
            Check(document.SystemIcon is null && damaged.SystemIcon is null && folder.SystemIcon is null && picture.Thumbnail is null,
                "Leaving the viewport releases native icons and thumbnails");
        }
        using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
        var request = icons.ReadAsync(document.Item, cancelled.Token);
        Pump(request.ContinueWith(_ => { }));
        Check(request.IsCanceled, "Cancelled icon requests do not query the platform");
        if (!OperatingSystem.IsWindows()) return;

        var zipItems = Enumerable.Range(0, 8).Select(index =>
        {
            var path = Path.Combine(fixture, $"large-icon-{index}.zip");
            using (var archive = System.IO.Compression.ZipFile.Open(path, System.IO.Compression.ZipArchiveMode.Create)) archive.CreateEntry("empty");
            return new ContentItem(ContentLocation.Local(path), Path.GetFileName(path), false, null);
        }).ToArray();
        for (var pass = 0; pass < 2; pass++)
        {
            var requests = Task.WhenAll(zipItems.Select(item => icons.ReadAsync(item, CancellationToken.None)));
            Pump(requests, 15000);
            foreach (var image in requests.Result)
            {
                using var icon = image;
                Check(icon is not null, "Concurrent ZIP files receive native artwork");
                var bytes = new byte[icon!.PixelSize.Width * icon.PixelSize.Height * 4];
                var pixels = System.Runtime.InteropServices.Marshal.AllocHGlobal(bytes.Length);
                try
                {
                    icon.CopyPixels(new PixelRect(icon.PixelSize), pixels, bytes.Length, icon.PixelSize.Width * 4);
                    System.Runtime.InteropServices.Marshal.Copy(pixels, bytes, 0, bytes.Length);
                }
                finally { System.Runtime.InteropServices.Marshal.FreeHGlobal(pixels); }
                var coverage = Enumerable.Range(0, bytes.Length / 4).Count(i => bytes[i * 4 + 3] > 32) / (double)(bytes.Length / 4);
                Console.WriteLine($"ZIP icon pass {pass}: {icon.PixelSize} / visible coverage {coverage:F3}");
                icon.Save(Path.Combine(Path.GetTempPath(), "LazyCat-zip-icon-diagnostic.png"));
                Check(coverage > 0.10, "ZIP icon artwork fills its bitmap rather than showing a tiny icon in transparent padding");
            }
        }

        var mixed = Path.Combine(fixture, "mixed-format-icons");
        Directory.CreateDirectory(mixed);
        var extensions = FileFormats.ImageExtensions.Concat(new[]
        {
            ".zip", ".cbz", ".rar", ".cbr", ".7z", ".tar", ".gz", ".pdf", ".epub", ".azw3", ".mobi",
            ".doc", ".docx", ".xls", ".xlsx", ".ppt", ".pptx", ".csv", ".psd", ".psb", ".dwg", ".dxf",
            ".txt", ".rtf", ".html", ".json", ".xml", ".mp3", ".wav", ".flac", ".ogg", ".m4a", ".aac",
            ".mp4", ".avi", ".mkv", ".mov", ".wmv", ".exe", ".dll", ".lnk", ".url", ".ico", ".svg",
            ".tif", ".tiff", ".avif", ".heic", ".iso", ".bat", ".ps1", ".lazycat-unknown", ""
        }).Distinct().ToArray();
        foreach (var extension in extensions)
        {
            var items = Enumerable.Range(0, 2).Select(index =>
            {
                var path = Path.Combine(mixed, $"sample-{index}{extension}");
                if (extension == ".exe") File.Copy(typeof(MainWindow).Assembly.Location.Replace(".dll", ".exe"), path);
                else File.WriteAllText(path, "Icon lookup fixture, not a format decoder sample.");
                return new ContentItem(ContentLocation.Local(path), Path.GetFileName(path), false, null);
            }).ToArray();
            var requestIcons = Task.WhenAll(items.Select(item => icons.ReadAsync(item, CancellationToken.None)));
            Pump(requestIcons, 15000);
            using var firstIcon = requestIcons.Result[0];
            using var secondIcon = requestIcons.Result[1];
            Check(firstIcon is not null && secondIcon is not null && IconCoverage(firstIcon) > 0.10 && IconCoverage(secondIcon) > 0.10,
                $"Large native icon artwork works for {extension switch { "" => "extensionless files", _ => extension }} (two concurrent files)");
        }

        var custom = Path.Combine(fixture, "custom-icon-folder");
        Directory.CreateDirectory(custom);
        var ico = Path.Combine(fixture, "red.ico");
        using (var writer = new BinaryWriter(File.Create(ico)))
        {
            writer.Write((ushort)0); writer.Write((ushort)1); writer.Write((ushort)1);
            writer.Write((byte)16); writer.Write((byte)16); writer.Write((byte)0); writer.Write((byte)0);
            writer.Write((ushort)1); writer.Write((ushort)32); writer.Write(1128); writer.Write(22);
            writer.Write(40); writer.Write(16); writer.Write(32); writer.Write((ushort)1); writer.Write((ushort)32);
            writer.Write(0); writer.Write(1024); writer.Write(0); writer.Write(0); writer.Write(0); writer.Write(0);
            for (var i = 0; i < 256; i++) writer.Write(new byte[] { 0, 0, 255, 255 });
            writer.Write(new byte[64]);
        }
        var ini = Path.Combine(custom, "desktop.ini");
        File.WriteAllText(ini, $"[.ShellClassInfo]\r\nIconResource={ico},0\r\n", System.Text.Encoding.Unicode);
        File.SetAttributes(ini, FileAttributes.Hidden | FileAttributes.System);
        File.SetAttributes(custom, FileAttributes.Directory | FileAttributes.ReadOnly);
        try
        {
            var result = icons.ReadAsync(new(ContentLocation.Local(custom), "custom", true, null), CancellationToken.None);
            Pump(result);
            using var bitmap = result.Result;
            Check(bitmap is not null, "Customized folder returns a native icon");
            var side = bitmap!.PixelSize.Width;
            var pixels = new byte[side * side * 4];
            var pinned = System.Runtime.InteropServices.GCHandle.Alloc(pixels, System.Runtime.InteropServices.GCHandleType.Pinned);
            try { bitmap!.CopyPixels(new PixelRect(0, 0, side, side), pinned.AddrOfPinnedObject(), pixels.Length, side * 4); }
            finally { pinned.Free(); }
            var center = (side / 2 * side + side / 2) * 4;
            Check(pixels[center + 2] > 240 && pixels[center] < 10 && pixels[center + 1] < 10 && pixels[center + 3] > 240,
                "Shell preserves the folder's assigned custom red icon");
        }
        finally
        {
            File.SetAttributes(ini, FileAttributes.Normal);
            File.SetAttributes(custom, FileAttributes.Directory);
        }
    }

    private static double IconCoverage(Bitmap bitmap)
    {
        var size = bitmap.PixelSize;
        var bytes = new byte[size.Width * size.Height * 4];
        var pixels = System.Runtime.InteropServices.Marshal.AllocHGlobal(bytes.Length);
        try
        {
            bitmap.CopyPixels(new PixelRect(size), pixels, bytes.Length, size.Width * 4);
            System.Runtime.InteropServices.Marshal.Copy(pixels, bytes, 0, bytes.Length);
            return Enumerable.Range(0, bytes.Length / 4).Count(i => bytes[i * 4 + 3] > 32) / (double)(bytes.Length / 4);
        }
        finally { System.Runtime.InteropServices.Marshal.FreeHGlobal(pixels); }
    }

    private sealed class StartupIcons : Application
    {
        public static string Folder = "";
        public override void Initialize() => Styles.Add(new Avalonia.Themes.Fluent.FluentTheme());
        public override void OnFrameworkInitializationCompleted()
        {
            if (ApplicationLifetime is Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime desktop)
            {
                var window = new MainWindow(new RecentFilesStore(Path.Combine(Folder, "startup-history.json")))
                    { ShowInTaskbar = false, Opacity = 0, Position = new PixelPoint(-20000, -20000) };
                desktop.MainWindow = window;
                window.Opened += async (_, _) =>
                {
                    try
                    {
                        var open = typeof(MainWindow).GetMethod("OpenDirectory", BindingFlags.Instance | BindingFlags.NonPublic,
                            null, new[] { typeof(string), typeof(string) }, null)!;
                        await (Task)open.Invoke(window, new object?[] { Folder, null })!;
                        var grid = window.FindControl<FileGrid>("FileList")!;
                        var watch = Stopwatch.StartNew();
                        FileEntry[] visible;
                        do
                        {
                            await Task.Delay(50);
                            visible = grid.FindControl<ListBox>("RowsList")!.GetRealizedContainers().OfType<ListBoxItem>()
                                .Select(c => c.Content).OfType<FileGridRow>().SelectMany(r => r.Entries).ToArray();
                        } while ((visible.Length == 0 || visible.Any(e => !e.HasThumbnail && !e.HasSystemIcon)) && watch.ElapsedMilliseconds < 10000);
                        var missing = visible.Where(e => !e.HasThumbnail && !e.HasSystemIcon).Select(e => e.Name).ToArray();
                        Console.WriteLine($"Native startup icons: {visible.Length} visible, {missing.Length} missing; {string.Join(',', missing)}");
                        Console.WriteLine(string.Join("; ", visible.Select(e => $"{e.Name}: {e.SystemIcon?.PixelSize.ToString() ?? "thumbnail"}")));
                        desktop.Shutdown(visible.Length > 0 && missing.Length == 0 ? 0 : 1);
                    }
                    catch (Exception ex) { Console.Error.WriteLine(ex); desktop.Shutdown(1); }
                };
            }
            base.OnFrameworkInitializationCompleted();
        }
    }

    private static void Pump(Task task, int milliseconds = 5000)
    {
        var timeout = Stopwatch.StartNew();
        while (!task.IsCompleted && timeout.ElapsedMilliseconds < milliseconds)
        { Dispatcher.UIThread.RunJobs(); Thread.Sleep(1); }
        if (!task.IsCompleted) throw new TimeoutException();
        task.GetAwaiter().GetResult();
    }

    private static void WaitUntil(Func<bool> condition, int milliseconds = 5000)
    {
        var timeout = Stopwatch.StartNew();
        while (!condition() && timeout.ElapsedMilliseconds < milliseconds)
        { Dispatcher.UIThread.RunJobs(); Thread.Sleep(1); }
        if (!condition()) throw new TimeoutException();
    }

    private sealed class BlockingThumbnails : ISystemThumbnailProvider
    {
        public int Started { get; private set; }
        public int Cancelled { get; private set; }
        public int Peak { get; private set; }
        private int running;
        public TaskCompletionSource<bool> Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public async Task<Bitmap?> ReadAsync(ContentLocation location, int width, CancellationToken token)
        {
            Started++;
            Peak = Math.Max(Peak, ++running);
            try { await Release.Task.WaitAsync(token); return null; }
            catch (OperationCanceledException) { Cancelled++; throw; }
            finally { running--; }
        }
    }

    private static void Check(bool success, string description)
    {
        if (!success) throw new Exception(description);
        Console.WriteLine("PASS: " + description);
    }
}
