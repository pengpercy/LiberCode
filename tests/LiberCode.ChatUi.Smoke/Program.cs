using Avalonia;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Styling;
using LiberCode;
using LiberCode.ChatUi.Smoke;

if (args is ["--only", "native-main-workspace-zoom"] or ["--only", "native-main-workspace-zoom", "--dark"] or ["--dark", "--only", "native-main-workspace-zoom"])
    return ChatControlChecks.NativeMainWorkspaceZoom(args.Contains("--dark", StringComparer.Ordinal));

if (args is ["--only", "native-desktop-exit-pending-draft"] or ["--only", "native-desktop-exit-pending-draft", "--dark"] or ["--dark", "--only", "native-desktop-exit-pending-draft"])
    return ChatControlChecks.NativeDesktopExitPendingDraft(args.Contains("--dark", StringComparer.Ordinal));

if (args is [ChatControlChecks.DefaultOutputLimit134ProbeSwitch, var limitVariant])
    return await ChatControlChecks.NativeProcessDefaultOutputLimit134Probe(limitVariant);

if (args is [ChatControlChecks.DefaultOutputLimit134GuardProbeSwitch, var limitGuardVariant])
    return await ChatControlChecks.NativeProcessDefaultOutputLimit134GuardProbe(limitGuardVariant);

if (args is [ChatControlChecks.StdinBeforeExitProbeSwitch])
    return await ChatControlChecks.NativeProcessStdinEchoProbe();

if (args.FirstOrDefault() == "--scheduled-background-lease-probe")
    return await ChatControlChecks.ScheduledBackgroundLeaseProbe(args);

// Deliberately separate from the solution and release workflow. This exercises
// compiled controls on the headless desktop, not macOS or signed-in providers.
AppBuilder.Configure<App>().UseSkia().WithInterFont()
    .With(new FontManagerOptions { DefaultFamilyName = OperatingSystem.IsLinux() ? "DejaVu Sans" : "fonts:Inter#Inter" })
    .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
    .SetupWithoutStarting();

Application.Current!.RequestedThemeVariant = args.Contains("--dark", StringComparer.Ordinal)
    ? ThemeVariant.Dark : ThemeVariant.Light;
var onlyIndex = Array.IndexOf(args, "--only");
var only = onlyIndex < 0 ? null : args.ElementAtOrDefault(onlyIndex + 1);
if (only == "native-pptx-xml-member-limit198")
{
    ChatControlChecks.NativePptxXmlMemberLimit198();
    return 0;
}
if (only == "native-sidebar-rename-preserve-preference")
{
    ChatControlChecks.NativeSidebarRenamePreservePreference();
    return 0;
}
if (only == "native-auto-settle-opt-out-cas650")
{
    ChatControlChecks.NativeAutoSettleOptOutCas650();
    return 0;
}
if (only == "native-direct-snooze-exact-owner-boundary")
{
    ChatControlChecks.NativeDirectSnoozeExactOwnerBoundary();
    return 0;
}
if (only == "native-auto-settle-opt-out650")
{
    ChatControlChecks.NativeAutoSettleOptOut650();
    return 0;
}
if (only == "native-auto-settle-snooze-wake-search-menu")
{
    ChatControlChecks.NativeAutoSettleSnoozeWakeSearchMenu();
    return 0;
}
if (only == "native-legacy-snooze-peer-wake-refresh")
{
    ChatControlChecks.NativeLegacySnoozePeerWakeRefresh();
    return 0;
}
if (only == "native-snooze-expiry-peer-projection")
{
    ChatControlChecks.NativeSnoozeExpiryPeerProjection();
    return 0;
}
if (only == "native-snooze-expiry-peer-projection-busy")
{
    ChatControlChecks.NativeSnoozeExpiryPeerProjectionBusy();
    return 0;
}
if (only == "native-snooze-expiry-peer-projection-policy-guard")
{
    ChatControlChecks.NativeSnoozeExpiryPeerProjectionPolicyGuard();
    return 0;
}
if (only == "native-snooze-expiry-busy-retry-guards")
{
    ChatControlChecks.NativeSnoozeExpiryBusyRetryGuards();
    return 0;
}
if (only == "native-snooze-expiry-busy-retry")
{
    ChatControlChecks.NativeSnoozeExpiryBusyRetry();
    return 0;
}
if (only == "native-auto-settle-snooze-wake-aba313")
{
    ChatControlChecks.NativeAutoSettleSnoozeWakeAba313();
    return 0;
}
if (only == "native-auto-settle-snooze-wake-guards")
{
    ChatControlChecks.NativeAutoSettleSnoozeWakeGuards();
    return 0;
}
if (only == "native-auto-settle-snooze-wake-manual")
{
    ChatControlChecks.NativeAutoSettleSnoozeWakeManual();
    return 0;
}
if (only == "native-auto-settle-snooze-wake-timer")
{
    ChatControlChecks.NativeAutoSettleSnoozeWakeTimer();
    return 0;
}
if (only == "native-auto-settle-snooze-wake-manual313")
{
    ChatControlChecks.NativeAutoSettleSnoozeWakeManual313();
    return 0;
}
if (only == "native-auto-settle-snooze-wake-timer313")
{
    ChatControlChecks.NativeAutoSettleSnoozeWakeTimer313();
    return 0;
}
if (only == "native-auto-settle-scheduler")
{
    ChatControlChecks.NativeAutoSettleScheduler();
    return 0;
}
if (only == "native-auto-settle-inactivity")
{
    ChatControlChecks.NativeAutoSettleInactivity();
    return 0;
}
if (only == "native-auto-settle-policy")
{
    ChatControlChecks.NativeAutoSettlePolicy();
    return 0;
}
if (only == "native-auto-settle-days-frozen14")
{
    ChatControlChecks.NativeAutoSettleDaysFrozen14();
    return 0;
}
if (only == "native-auto-settle-days-invalid26-guards")
{
    ChatControlChecks.NativeAutoSettleDaysInvalid26AndGuards();
    return 0;
}
if (only == "native-process-default-output-limit-134")
{
    ChatControlChecks.NativeProcessDefaultOutputLimit134();
    return 0;
}
if (only == "native-process-default-output-limit-134-guards")
{
    ChatControlChecks.NativeProcessDefaultOutputLimit134Guards();
    return 0;
}
if (only == "native-process-stdin-before-exit")
{
    ChatControlChecks.NativeProcessStdinBeforeExit();
    return 0;
}
if (only == "native-local-reference-cost")
{
    ChatControlChecks.NativeLocalReferenceCost();
    return 0;
}
if (only == "native-local-model-rate-table")
{
    ChatControlChecks.NativeLocalModelRateTable();
    return 0;
}
if (only == "native-model-legacy-auto-default")
{
    ChatControlChecks.NativeModelLegacyAutoDefault();
    return 0;
}
if (only == "native-saved-claude-optionless")
{
    ChatControlChecks.NativeSavedClaudeOptionless();
    return 0;
}
if (only == "native-model-default-frozen-365")
{
    ChatControlChecks.NativeModelDefaultFrozen365();
    return 0;
}
if (only == "native-gtk-primary-paste")
{
    ChatControlChecks.NativeGtkPrimaryPaste();
    return 0;
}
if (only == "native-palette-workspace-focus-actions")
{
    ChatControlChecks.NativePaletteWorkspaceFocusActions();
    return 0;
}
if (only == "native-palette-go-to-file")
{
    ChatControlChecks.NativePaletteGoToFile();
    return 0;
}
if (only == "native-palette-root-recent")
{
    ChatControlChecks.NativePaletteRootRecent();
    return 0;
}
if (only == "native-palette-empty-backspace")
{
    ChatControlChecks.NativePaletteEmptyBackspace();
    return 0;
}
if (only == "native-palette-local-thread-subtitle")
{
    ChatControlChecks.NativePaletteLocalThreadSubtitle();
    return 0;
}
if (only == "native-xlsx-shift-click")
{
    ChatControlChecks.NativeXlsxShiftClick();
    return 0;
}
if (only == "native-xlsx-range-copy-key")
{
    ChatControlChecks.NativeXlsxCachedRangeCopy(keyboard: true);
    return 0;
}
if (only == "native-xlsx-cached-range-copy")
{
    ChatControlChecks.NativeXlsxCachedRangeCopy();
    return 0;
}

if (only == "native-details-saved-branch-pending")
{
    ChatControlChecks.NativeDetailsSavedBranchPending();
    return 0;
}

if (only == "native-draft-project-live-label")
{
    ChatControlChecks.NativeDraftProjectLiveLabel();
    return 0;
}
if (only == "native-draft-project-label-filter")
{
    ChatControlChecks.NativeDraftProjectLabelFilter();
    return 0;
}
if (only == "native-account-usage-pace-bars")
{
    ChatControlChecks.NativeAccountUsagePaceBars();
    return 0;
}
if (only == "native-account-usage-settings-regression")
{
    ChatControlChecks.UsageLimitSettings();
    return 0;
}
if (only == "native-local-usage-24h")
{
    ChatControlChecks.NativeLocalUsage24Hours();
    return 0;
}
if (only == "native-local-token-invalid-warning")
{
    ChatControlChecks.NativeLocalTokenInvalidWarning();
    return 0;
}
if (only == "native-local-token-model-filter-reload")
{
    ChatControlChecks.NativeLocalTokenModelFilterReload();
    return 0;
}
if (only == "native-local-token-model-filter")
{
    ChatControlChecks.NativeLocalTokenModelFilter();
    return 0;
}
if (only == "native-local-reference-cost-chart")
{
    ChatControlChecks.NativeLocalReferenceCostChart();
    return 0;
}
if (only == "native-local-token-chart")
{
    ChatControlChecks.NativeLocalTokenChart();
    return 0;
}
if (only == "native-usage-exact-hourly152")
{
    ChatControlChecks.NativeUsageExactHourly152();
    return 0;
}
if (only == "native-local-response-fork-group-1639")
{
    ChatControlChecks.NativeLocalResponseForkGroup();
    return 0;
}
if (only == "native-deleted-fork-source")
{
    ChatControlChecks.NativeDeletedForkSource();
    return 0;
}
if (only == "native-local-model-token-usage")
{
    ChatControlChecks.NativeLocalModelTokenUsage();
    return 0;
}
if (only == "native-literal-file-citation")
{
    ChatControlChecks.NativeLiteralFileCitation();
    return 0;
}
if (only == "native-chatmarkdown-triple-682")
{
    ChatControlChecks.NativeChatMarkdownTriple682();
    return 0;
}
if (only == "native-raw-citation-drag-triple-click")
{
    ChatControlChecks.NativeRawCitationDragTripleClick();
    return 0;
}
if (only == "native-frozen-editor-file-pair")
{
    ChatControlChecks.NativeFrozenEditorSameFilePair();
    return 0;
}
if (only == "native-editor-citations")
{
    ChatControlChecks.NativeEditorCitations();
    Console.WriteLine("native editor citations regression completed: existing native assertions returned");
    return 0;
}
if (only == "native-hosted-thread")
{
    ChatControlChecks.NativeHostedThread();
    return 0;
}
if (only == "native-empty-citation-send")
{
    ChatControlChecks.NativeCitationCommentUnmount(sendEmpty: true);
    return 0;
}
if (only == "native-stale-citation-send-refusal")
{
    ChatControlChecks.NativeCitationCommentUnmount(sendEmpty: true, staleDraft: true);
    return 0;
}
if (only == "native-assistant-quote-passages")
{
    ChatControlChecks.NativeAssistantQuotePassages();
    return 0;
}
if (only == "native-project-icon-custom-color")
{
    ChatControlChecks.NativeProjectIconCustomColor();
    return 0;
}
if (only == "native-citation-comment-length")
{
    ChatControlChecks.NativeCitationCommentUnmount(lengthPreview: true);
    return 0;
}
if (only == "native-citation-comment-length-history")
{
    ChatControlChecks.NativeCitationCommentUnmount(historyPreview: true);
    return 0;
}
if (only == "native-citation-comment-unmount")
{
    ChatControlChecks.NativeCitationCommentUnmount();
    return 0;
}
if (only == "native-managed-project-folder-after-shutdown")
{
    ChatControlChecks.NativeManagedProjectFolderAfterShutdown();
    return 0;
}
if (only == "native-create-managed-project-folder")
{
    ChatControlChecks.NativeCreateManagedProjectFolder();
    return 0;
}
if (only == "native-citation-comment-outside-press")
{
    ChatControlChecks.NativeCitationCommentUnmount(outsidePress: true);
    return 0;
}
if (only == "native-sidebar-human-activity")
{
    ChatControlChecks.NativeSidebarHumanActivity();
    return 0;
}
if (only == "native-citation-comment-mid-text")
{
    ChatControlChecks.NativeCitationCommentMidText();
    return 0;
}
if (only == "native-citation-comment-keyboard-save")
{
    ChatControlChecks.NativeCitationCommentUnmount(keyboardSave: true);
    return 0;
}
if (only == "native-assistant-quote-multiline-282")
{
    ChatControlChecks.NativeAssistantQuoteMultiline282();
    return 0;
}
if (only == "native-assistant-quote-multiline-282-guards")
{
    ChatControlChecks.NativeAssistantQuoteMultiline282Guards();
    return 0;
}
if (only == "native-assistant-quote")
{
    ChatControlChecks.NativeAssistantQuote();
    return 0;
}
if (only == "native-timeline-progress-active-revisit")
{
    ChatControlChecks.NativeTimelineProgressAnnouncement(revisitActive: true);
    return 0;
}
if (only == "native-worklog-commandless-729-guards")
{
    ChatControlChecks.NativeWorkLogCommandless729Guards();
    return 0;
}
if (only == "native-worklog-commandless-729")
{
    ChatControlChecks.NativeWorkLogCommandless729();
    return 0;
}
if (only == "native-timeline-progress-announcement")
{
    ChatControlChecks.NativeTimelineProgressAnnouncement();
    return 0;
}
if (only == "native-streamed-typescript-highlight")
{
    ChatControlChecks.NativeStreamedTypeScriptHighlight();
    return 0;
}
if (only == "native-thread-immutable-revisions-frozen-460")
{
    ChatControlChecks.NativeThreadImmutableRevisionsFrozen460();
    return 0;
}
if (only == "native-paragraph-document-wide-math")
{
    ChatControlChecks.NativeParagraphResponseStreaming(documentWide: true);
    return 0;
}
if (only == "native-paragraph-response-streaming")
{
    ChatControlChecks.NativeParagraphResponseStreaming();
    return 0;
}
if (only == "native-streaming-selection")
{
    ChatControlChecks.NativeStreamingSelection();
    return 0;
}
if (only == "native-transcript-numeric-exponent-frozen-816")
{
    ChatControlChecks.NativeTranscriptNumericExponentFrozen816();
    return 0;
}
if (only == "native-inline-code-partial-copy")
{
    await ChatControlChecks.NativeInlineCodePartialCopy();
    return 0;
}
if (only == "native-typography-heading-metrics")
{
    await ChatControlChecks.NativeTypographyHeadingMetrics();
    return 0;
}
if (only == "native-heading-markdown-clipboard")
{
    await ChatControlChecks.NativeHeadingMarkdownClipboard();
    return 0;
}
if (only == "native-markdown-list-rich-copy")
{
    await ChatControlChecks.NativeMarkdownListRichCopy();
    return 0;
}
if (only == "native-list-code-selection")
{
    await ChatControlChecks.NativeListCodeSelection();
    return 0;
}

if (only == "native-rendered-code-container-clipboard")
{
    await ChatControlChecks.NativeRenderedCodeContainerClipboard();
    return 0;
}
if (only == "native-sidebar-multi-click")
{
    ChatControlChecks.NativeSidebarMultiClick();
    return 0;
}
if (only == "native-sidebar-own-shift")
{
    ChatControlChecks.NativeSidebarOwnShift();
    return 0;
}
if (only == "native-sidebar-unpin-expiry")
{
    ChatControlChecks.NativeSidebarUnpinExpiry();
    return 0;
}
if (only == "native-sidebar-snoozed-unpin-undo")
{
    ChatControlChecks.NativeSidebarSnoozedUnpinUndo();
    return 0;
}
if (only == "native-sidebar-unpin-undo")
{
    ChatControlChecks.NativeSidebarUnpinUndo();
    return 0;
}
if (only == "native-sidebar-small-shift")
{
    ChatControlChecks.NativeSidebarSmallShift();
    return 0;
}
if (only == "native-sidebar-passive-shift")
{
    ChatControlChecks.NativeSidebarPassiveShift();
    return 0;
}
if (only == "native-recorded-command-tail")
{
    ChatControlChecks.NativeRecordedCommandTail();
    return 0;
}
if (only == "native-recorded-hunks")
{
    ChatControlChecks.NativeRecordedHunks();
    return 0;
}
if (only == "native-recorded-file-diff")
{
    ChatControlChecks.NativeRecordedFileDiff();
    return 0;
}
if (only == "native-live-recorded-edit")
{
    ChatControlChecks.NativeLiveRecordedEdit();
    return 0;
}
if (only == "native-recorded-edit-review")
{
    ChatControlChecks.NativeRecordedEditReview();
    return 0;
}
if (only == "native-recorded-truncated-edit")
{
    ChatControlChecks.NativeRecordedTruncatedEdit();
    return 0;
}
if (only == "native-recorded-edit-diff")
{
    ChatControlChecks.NativeRecordedEditDiff();
    return 0;
}
if (only == "native-mermaid-attachment-source-disclosure")
{
    ChatControlChecks.NativeMermaidAttachmentPreview(checkSourceDisclosure: true);
    return 0;
}
if (only == "native-mermaid-attachment-preview")
{
    ChatControlChecks.NativeMermaidAttachmentPreview();
    return 0;
}
if (only == "native-custom-model-label")
{
    ChatControlChecks.NativeCustomModelLabel();
    return 0;
}
if (only == "native-provider-model-visibility-peer563-direct")
{
    ChatControlChecks.NativeProviderModelVisibilityPeer563Direct();
    return 0;
}
if (only == "native-provider-model-visibility-peer563")
{
    ChatControlChecks.NativeProviderModelVisibilityPeer563();
    return 0;
}
if (only == "native-provider-model-visibility")
{
    ChatControlChecks.NativeProviderModelVisibility();
    return 0;
}
if (only == "native-alternate-picker-shortcut")
{
    ChatControlChecks.NativeAlternatePickerShortcut();
    return 0;
}
if (only == "native-composer-send-remap-settings")
{
    ChatControlChecks.NativeComposerSendRemapSettings();
    return 0;
}
if (only == "native-palette-held-shortcut")
{
    ChatControlChecks.NativePaletteHeldShortcut();
    return 0;
}
if (only == "native-palette-editable-focus")
{
    ChatControlChecks.NativePaletteEditableFocus();
    return 0;
}
if (only == "native-palette-shortcut-reset")
{
    ChatControlChecks.NativePaletteShortcutReset();
    return 0;
}
if (only == "native-model-shortcut-recording")
{
    ChatControlChecks.NativeModelShortcutRecording();
    return 0;
}
if (only == "native-composer-fence-exit")
{
    ChatControlChecks.NativeComposerFenceExit();
    return 0;
}
if (only == "native-assistant-mixed-list-bidi")
{
    ChatControlChecks.NativeAssistantMixedListBidi();
    return 0;
}
if (only == "native-assistant-rtl-markdown")
{
    ChatControlChecks.NativeAssistantRtlMarkdown();
    return 0;
}
if (only == "native-timeline-rtl-prose")
{
    ChatControlChecks.NativeTimelineRtlProse();
    return 0;
}
if (only == "native-composer-bold-line-split453")
{
    ChatControlChecks.NativeComposerBoldLineSplit453();
    return 0;
}
if (only == "native-composer-bold-line-split453-direct")
{
    ChatControlChecks.NativeComposerBoldLineSplit453Direct();
    return 0;
}
if (only == "native-composer-bold-bullet-line-split453")
{
    ChatControlChecks.NativeComposerBoldBulletLineSplit453();
    return 0;
}
if (only == "native-composer-bold-bullet-line-split453-direct")
{
    ChatControlChecks.NativeComposerBoldBulletLineSplit453Direct();
    return 0;
}
if (only == "native-composer-bold-line-split453-list-guards")
{
    ChatControlChecks.NativeComposerBoldLineSplit453ListGuards();
    return 0;
}
if (only == "native-composer-list-continuation-preference")
{
    ChatControlChecks.NativeComposerListContinuationPreference();
    return 0;
}
if (only == "native-composer-rtl-newline")
{
    ChatControlChecks.NativeComposerRtlNewline();
    return 0;
}
if (only == "native-composer-typed-closer")
{
    ChatControlChecks.NativeComposerTypedCloser();
    return 0;
}
if (only == "native-composer-third-enter")
{
    ChatControlChecks.NativeComposerThirdEnter();
    return 0;
}
if (only == "native-settled-chat-footnote-scope")
{
    ChatControlChecks.NativeSettledChatFootnoteScope();
    return 0;
}
if (only == "native-settled-chat-footnote")
{
    ChatControlChecks.NativeSettledChatFootnote();
    return 0;
}
if (only == "native-chat-plain-pre")
{
    await ChatControlChecks.NativeChatPlainPre();
    return 0;
}
if (only == "native-inline-markdown-disclosure")
{
    await ChatControlChecks.NativeInlineMarkdownDisclosure();
    return 0;
}
if (only == "native-markdown-split-disclosure")
{
    ChatControlChecks.NativeMarkdownSplitDisclosure();
    return 0;
}
if (only == "native-markdown-disclosure")
{
    ChatControlChecks.NativeMarkdownDisclosure();
    return 0;
}
if (only == "native-markdown-table-png")
{
    ChatControlChecks.NativeMarkdownTablePng();
    return 0;
}
if (only == "native-table-row-trailing-empty-cell")
{
    ChatControlChecks.NativeTableRowTrailingEmptyCell();
    return 0;
}
if (only == "native-table-trailing-empty-cell")
{
    ChatControlChecks.NativeTableTrailingEmptyCell();
    return 0;
}
if (only == "native-table-adjacent-paragraph")
{
    ChatControlChecks.NativeTableAdjacentParagraph();
    return 0;
}
if (only == "native-table-adjacent-paragraph-boundaries")
{
    ChatControlChecks.NativeTableAdjacentParagraphBoundaries();
    return 0;
}
if (only == "native-local-stale-settings-scope")
{
    ChatControlChecks.NativeLocalStaleSettingsScope();
    return 0;
}
if (only == "native-local-stale-settings-scope-boundaries")
{
    ChatControlChecks.NativeLocalStaleSettingsScopeBoundaries();
    return 0;
}
if (only == "native-local-settings-scope-ssh-regressions")
{
    ChatControlChecks.NativeLocalSettingsScopeSshRegressions();
    return 0;
}
if (only == "native-markdown-table-html")
{
    ChatControlChecks.NativeMarkdownTableHtml();
    return 0;
}
if (only == "native-markdown-table-break")
{
    ChatControlChecks.NativeMarkdownTableBreak();
    ChatControlChecks.NativeMarkdownTableBreakBoundaries();
    return 0;
}
if (only == "native-inspector-width-keyboard")
{
    ChatControlChecks.NativeInspectorWidthPreference(keyboard: true);
    return 0;
}
if (only == "native-inspector-width-preference")
{
    ChatControlChecks.NativeInspectorWidthPreference();
    return 0;
}
if (only == "native-gitlab-project-merge-strategies")
{
    ChatControlChecks.GitLabInspectorReadOnly(mergeStrategies: true);
    return 0;
}
if (only == "native-sidebar-missing-worktree")
{
    ChatControlChecks.NativeSidebarMissingWorktree();
    Console.WriteLine("native sidebar missing worktree regression accepted: all existing assertions completed");
    return 0;
}
if (only == "native-collapsed-plan-fence")
{
    ChatControlChecks.NativeCollapsedPlanFence();
    return 0;
}
if (only == "native-sidebar-plan-ready")
{
    ChatControlChecks.NativeSidebarPlanReady();
    return 0;
}
if (only == "native-gitlab-reviewer-roster")
{
    ChatControlChecks.GitLabInspectorReadOnly(mrReviewers: true);
    return 0;
}
if (only == "native-gitlab-mr-permissions")
{
    ChatControlChecks.GitLabInspectorReadOnly(mrPermissions: true);
    return 0;
}
if (only == "native-gitlab-exact-reference")
{
    ChatControlChecks.GitLabInspectorReadOnly(exactReferences: true);
    return 0;
}
if (only == "native-gitlab-local-cooldown")
{
    ChatControlChecks.GitLabInspectorReadOnly(rateLimited: true, honorCooldown: true);
    return 0;
}
if (only == "native-gitlab-rate-limit")
{
    ChatControlChecks.GitLabInspectorReadOnly(rateLimited: true);
    return 0;
}
if (only == "native-gitlab-fork-indicator")
{
    ChatControlChecks.GitLabInspectorReadOnly();
    return 0;
}
if (only == "native-mac-webstorm")
{
    ChatControlChecks.NativeMacWebStorm();
    return 0;
}
if (only == "native-inspector-editor-position")
{
    ChatControlChecks.InspectorEditorPosition();
    return 0;
}
if (only == "native-desktop-child-gui-mode")
{
    ChatControlChecks.DesktopChildGuiMode();
    return 0;
}
if (only == "native-linux-reveal-selection")
{
    ChatControlChecks.LinuxRevealSelection();
    return 0;
}
if (only == "native-zed-discovery")
{
    ChatControlChecks.NativeZedDiscovery();
    return 0;
}
if (only == "native-vscode-workspace-open")
{
    ChatControlChecks.VsCodeWorkspaceOpen();
    return 0;
}
if (only == "native-appimage-desktop-launch")
{
    ChatControlChecks.AppImageDesktopLaunch();
    return 0;
}
if (only == "native-pull-keeps-selected-branch")
{
    ChatControlChecks.PullKeepsSelectedBranch();
    return 0;
}
if (only == "native-pull-refuses-unscoped-fetch")
{
    ChatControlChecks.PullCurrentUpstream(refuseUnconfigured: true);
    return 0;
}
if (only == "native-pull-restores-configured-upstream")
{
    ChatControlChecks.PullCurrentUpstream(missingTracking: true);
    return 0;
}
if (only == "native-pull-current-upstream")
{
    ChatControlChecks.PullCurrentUpstream();
    return 0;
}
if (only == "native-safe-git-pull-feedback")
{
    ChatControlChecks.SafeGitPullFeedback();
    return 0;
}
if (only == "native-terminal-managed-recovery")
{
    ChatControlChecks.ManagedTerminalRecovery();
    return 0;
}
if (only == "native-terminal-conversation-reuse")
{
    ChatControlChecks.ConversationTerminalReuse();
    return 0;
}
if (only == "native-live-diff-comparison-base")
{
    ChatControlChecks.LiveDiffComparisonBase();
    return 0;
}
if (only == "native-worktree-branch-aliases")
{
    ChatControlChecks.NativeWorktreeBranchAliases();
    return 0;
}
if (only == "native-git-read-lanes")
{
    ChatControlChecks.NativeGitReadLanes();
    return 0;
}
if (only == "native-branch-switch-index-lock")
{
    ChatControlChecks.NativeBranchSwitchIndexLock();
    return 0;
}
if (only == "native-live-branch-picker-refresh")
{
    ChatControlChecks.LiveBranchPickerRefresh();
    return 0;
}
if (only == "native-workspace-svg-sent-regression")
{
    ChatControlChecks.NativeWorkspaceSvgSentRegression();
    return 0;
}
if (only == "native-workspace-svg-source-mode")
{
    ChatControlChecks.NativeWorkspaceSvgSourceMode();
    return 0;
}
if (only == "native-workspace-svg-preview")
{
    ChatControlChecks.NativeWorkspaceSvgPreview();
    return 0;
}
if (only == "native-delimited-ragged-grid")
{
    ChatControlChecks.NativeDelimitedRaggedGrid();
    return 0;
}
if (only == "native-delimited-cell-copy")
{
    ChatControlChecks.NativeDelimitedCellCopy();
    return 0;
}
if (only == "native-delimited-readonly-grid")
{
    ChatControlChecks.NativeDelimitedReadOnlyGrid();
    return 0;
}
if (only == "native-delimited-grid-limits")
{
    ChatControlChecks.NativeDelimitedGridLimits();
    return 0;
}
if (only == "native-delimited-preview-byte-size")
{
    ChatControlChecks.NativeDelimitedPreviewByteSize();
    return 0;
}
if (only == "native-thread-details-shipping")
{
    ChatControlChecks.ThreadDetailsShipping();
    return 0;
}
if (only == "native-branch-label-tail")
{
    ChatControlChecks.NativeBranchLabelTail();
    return 0;
}
if (only == "native-thread-details-actual-upstream")
{
    ChatControlChecks.ThreadDetailsActualUpstream();
    return 0;
}
if (only == "native-worktree-layout-review-cancel")
{
    ChatControlChecks.NativeWorktreeLayoutReviewCancel();
    return 0;
}
if (only == "native-worktree-availability")
{
    ChatControlChecks.NativeWorktreeAvailability();
    return 0;
}
if (only == "native-worktree-commit")
{
    ChatControlChecks.NativeWorktreeCommit();
    return 0;
}
if (only == "native-worktree-base-search")
{
    ChatControlChecks.NativeWorktreeBasePicker();
    return 0;
}
if (only == "native-thread-details-synced-branch-default")
{
    ChatControlChecks.NativeSyncedBranchDefaultDivergence();
    return 0;
}
if (only == "native-worktree-cleanup-activity")
{
    ChatControlChecks.WorktreeCleanupActivity();
    return 0;
}
if (only == "native-sidebar-double-click-rename")
{
    ChatControlChecks.T3NativeSidebarRenameFocus(pointerDoubleClick: true);
    return 0;
}
if (only == "native-imported-sidebar-menu30")
{
    ChatControlChecks.NativeImportedSidebarMenu30();
    return 0;
}
if (only == "native-sidebar-menu-keyboard-request")
{
    ChatControlChecks.T3NativeSidebarRenameFocus(keyboardRequest: true);
    ChatControlChecks.T3SidebarStableNavigation();
    return 0;
}
if (only == "native-sidebar-menu-levels")
{
    ChatControlChecks.T3NativeSidebarRenameFocus(submenuLevels: true);
    return 0;
}
if (only == "native-sidebar-menu-space")
{
    ChatControlChecks.T3NativeSidebarRenameFocus(activateWithSpace: true);
    return 0;
}
if (only == "native-context-menu-keyboard")
{
    ChatControlChecks.T3NativeContextMenuKeyboard();
    ChatControlChecks.T3NativeContextMenuRequest();
    return 0;
}
if (only == "native-sidebar-age")
{
    ChatControlChecks.NativeSidebarAge();
    return 0;
}
if (only == "native-sidebar-long-device564")
{
    ChatControlChecks.NativeSidebarLongDevice564();
    return 0;
}
if (only == "native-sidebar-row-layout")
{
    ChatControlChecks.T3NativeSidebarRowLayout();
    return 0;
}
if (only == "markdown-table-csv")
{
    ChatControlChecks.T3MarkdownTableCsv();
    ChatControlChecks.T3MarkdownTableForChat();
    return 0;
}
if (only == "native-settled-shelf-ordering")
{
    ChatControlChecks.T3NativeSettledShelfOrdering();
    return 0;
}
if (only == "native-timeline-wheel-routing")
{
    ChatControlChecks.T3TimelineWheelRouting();
    return 0;
}
if (only == "native-deferred-diff-reveal")
{
    ChatControlChecks.NativeDeferredDiffReveal();
    return 0;
}
if (only == "native-diff-word-mark")
{
    ChatControlChecks.NativeDiffWordMark();
    return 0;
}
if (only == "native-diff-mixed-typescript174")
{
    ChatControlChecks.NativeDiffMixedTypeScript174();
    return 0;
}
if (only == "native-diff-mixed-offset174")
{
    ChatControlChecks.NativeDiffMixedOffset174();
    return 0;
}
if (only == "native-diff-typescript-syntax")
{
    ChatControlChecks.NativeDiffTypeScriptSyntax();
    return 0;
}
if (only == "native-diff-current-file-context")
{
    ChatControlChecks.NativeDiffCurrentFileContext();
    return 0;
}
if (only == "native-diff-jump-all-folders")
{
    ChatControlChecks.NativeDiffJumpAllFolders();
    return 0;
}
if (only == "native-diff-jump-folder-collapse")
{
    ChatControlChecks.NativeDiffJumpFolderCollapse();
    return 0;
}
if (only == "native-diff-file-jump")
{
    ChatControlChecks.NativeDiffFileJump();
    return 0;
}
if (only == "native-diff-reading-position")
{
    ChatControlChecks.T3NativeDiffReadingPosition();
    return 0;
}
if (only == "native-timeline-reflow-reading-anchor")
{
    ChatControlChecks.NativeTimelineReflowReadingAnchor();
    return 0;
}
if (only == "native-direct-followup-timeline-anchor")
{
    ChatControlChecks.NativeDirectFollowUpTimelineAnchor();
    return 0;
}
if (only == "native-timeline-new-turn-anchor")
{
    ChatControlChecks.T3TimelineNewTurnAnchor();
    return 0;
}
if (only == "native-diff-refresh")
{
    ChatControlChecks.T3NativeDiffRefresh();
    return 0;
}
if (only == "native-diff-cancel-on-hide")
{
    ChatControlChecks.DiffCancelOnHide();
    return 0;
}
if (only == "native-pr-seen-head-reload")
{
    ChatControlChecks.NativePrSeenHeadReload();
    return 0;
}
if (only == "native-pr-passive-seen-head")
{
    ChatControlChecks.NativePrPassiveSeenHead();
    return 0;
}
if (only == "native-pr-activity-virtual-commits")
{
    ChatControlChecks.NativePrActivityVirtualCommits();
    return 0;
}
if (only == "native-pr-hover-observation")
{
    ChatControlChecks.NativePrHoverObservation();
    return 0;
}
if (only == "native-pr-activity-timeline")
{
    ChatControlChecks.NativePrActivityTimeline();
    return 0;
}
if (only == "native-pr-activity-repository")
{
    ChatControlChecks.NativePrActivityReviewEvents(repositoryScopeOnly: true);
    return 0;
}
if (only == "native-pr-activity-dismissed")
{
    ChatControlChecks.NativePrActivityDismissed();
    return 0;
}
if (only == "native-pr-activity-review-events")
{
    ChatControlChecks.NativePrActivityReviewEvents();
    return 0;
}
if (only == "native-pull-request-review-verdicts")
{
    ChatControlChecks.NativePullRequestReviewVerdicts();
    return 0;
}
if (only == "native-markdown-fence-preview")
{
    await ChatControlChecks.NativeMarkdownFencePreview();
    return 0;
}
if (only == "native-git-diagnostic-limit")
{
    ChatControlChecks.NativeGitDiagnosticLimit();
    return 0;
}
if (only == "native-detached-git-snapshot")
{
    ChatControlChecks.NativeDetachedGitSnapshot();
    return 0;
}
if (only == "native-synced-draft")
{
    ChatControlChecks.NativeSyncedDraft();
    return 0;
}
if (only == "native-local-pr-draft-preview")
{
    ChatControlChecks.NativeLocalPullRequestDraftPreview();
    return 0;
}
if (only == "native-remote-tracking-fetch")
{
    ChatControlChecks.NativeRemoteTrackingFetch();
    return 0;
}
if (only == "native-file-tree-drag-selection")
{
    ChatControlChecks.NativeFileTreeMentionDrag(inspectSource: true);
    return 0;
}
if (only == "native-composer-text-drop")
{
    ChatControlChecks.NativeComposerTextDrop();
    return 0;
}
if (only == "native-thread-context-drop-dedup")
{
    ChatControlChecks.NativeThreadContextDrop(checkFreshDedup: true);
    return 0;
}
if (only == "native-thread-context-drop")
{
    ChatControlChecks.NativeThreadContextDrop();
    return 0;
}
if (only == "native-active-drop-to-settled")
{
    ChatControlChecks.NativeActiveDropToSettled();
    return 0;
}
if (only == "native-sidebar-explicit-return-receipt")
{
    ChatControlChecks.NativeSidebarExplicitReturnReceipt();
    return 0;
}
if (only == "native-settled-drop-to-active")
{
    ChatControlChecks.NativeSettledDropToActive();
    return 0;
}
if (only == "native-pinned-drop-to-active")
{
    ChatControlChecks.NativePinnedDropToActive();
    return 0;
}
if (only == "native-files-add-conversation")
{
    ChatControlChecks.NativeFilesAddConversation();
    return 0;
}
if (only == "native-files-copy-mention")
{
    ChatControlChecks.NativeFilesCopyMention();
    return 0;
}
if (only == "native-folder-tree-mention-drag")
{
    ChatControlChecks.NativeFolderTreeMentionDrag();
    return 0;
}
if (only == "native-file-tree-mention-drag")
{
    ChatControlChecks.NativeFileTreeMentionDrag();
    return 0;
}
if (only == "native-gitlab-description")
{
    ChatControlChecks.NativeGitLabDescription();
    return 0;
}
if (only == "native-gitlab-merged-source-branch")
{
    ChatControlChecks.NativeGitLabMergedSourceBranch();
    return 0;
}
if (only == "native-diff-base-deferred")
{
    ChatControlChecks.DiffBaseDeferred();
    return 0;
}
if (only == "native-diff-viewport-lazy-bodies")
{
    ChatControlChecks.NativeDiffViewportLazyBodies();
    ChatControlChecks.NativeDiffSameViewportRedraw();
    return 0;
}
if (only == "native-deleted-diff-review")
{
    ChatControlChecks.NativeDeletedDiffReview();
    return 0;
}
if (only == "native-diff-replacement-review")
{
    ChatControlChecks.NativeDiffReplacementReview();
    return 0;
}
if (only == "native-diff-same-hunk-range-review")
{
    ChatControlChecks.NativeDiffSameHunkRangeReview();
    return 0;
}
if (only == "native-diff-inline-context")
{
    ChatControlChecks.NativeDiffInlineContext();
    return 0;
}
if (only == "native-diff-wrap")
{
    ChatControlChecks.NativeDiffWrap();
    return 0;
}
if (only == "native-diff-line-clipping")
{
    ChatControlChecks.NativeDiffLineClipping();
    return 0;
}
if (only == "native-rename-diff-full-source")
{
    ChatControlChecks.NativeRenameDiffFullSource();
    return 0;
}
if (only == "native-diff-captured-counts-index")
{
    ChatControlChecks.NativeDiffCapturedCounts(indexOnly: true);
    return 0;
}
if (only == "native-diff-captured-counts")
{
    ChatControlChecks.NativeDiffCapturedCounts();
    return 0;
}
if (only == "native-diff-eof-newline")
{
    ChatControlChecks.NativeDiffEofNewline();
    return 0;
}
if (only == "native-diff-whitespace-full-source")
{
    ChatControlChecks.NativeDiffWhitespaceFullSource();
    return 0;
}
if (only == "native-diff-full-source-frozen59")
{
    ChatControlChecks.NativeDiffFullSourceFrozen59();
    return 0;
}
if (only == "native-stale-diff-full-source")
{
    ChatControlChecks.NativeStaleDiffFullSource();
    return 0;
}
if (only == "native-legacy-git-diff")
{
    ChatControlChecks.LegacyGitDiff();
    return 0;
}
if (only == "native-default-branch-changes")
{
    ChatControlChecks.NativeDefaultBranchChanges();
    return 0;
}
if (only == "native-diff-base-search")
{
    ChatControlChecks.DiffBaseSearch();
    return 0;
}
if (only == "native-diff-disclosure")
{
    ChatControlChecks.T3NativeDiffDisclosure();
    return 0;
}
if (only == "native-sidebar-toggle-shortcut")
{
    ChatControlChecks.NativeSidebarShortcut();
    return 0;
}
if (only == "native-sidebar-visibility-preference")
{
    ChatControlChecks.NativeSidebarVisibilityPreference();
    return 0;
}
if (only == "native-project-root-representative185")
{
    ChatControlChecks.NativeProjectRootRepresentative185();
    return 0;
}
if (only == "native-project-root-representative185-guards")
{
    ChatControlChecks.NativeProjectRootRepresentative185Guards();
    return 0;
}
if (only == "native-sidebar-icon-axis47")
{
    ChatControlChecks.NativeSidebarIconAxis47();
    return 0;
}
if (only == "native-sidebar-layout")
{
    ChatControlChecks.T3NativeSidebarLayout();
    return 0;
}
if (only == "native-cancel-large-plain-paste")
{
    ChatControlChecks.NativeCancelLargePlainPaste();
    return 0;
}
if (only == "native-terminal-shift-insert-paste")
{
    ChatControlChecks.NativeTerminalPasteControls(shiftInsert: true);
    return 0;
}
if (only == "native-terminal-paste-controls")
{
    ChatControlChecks.NativeTerminalPasteControls();
    return 0;
}
if (only == "native-terminal-mixed-utf8-clipboard")
{
    ChatControlChecks.NativeTerminalPasteControls(mixedUtf8: true);
    return 0;
}
if (only == "native-terminal-context-bottom")
{
    ChatControlChecks.NativeTerminalShiftPaging(contextBottom: true);
    return 0;
}
if (only == "native-terminal-shift-paging")
{
    ChatControlChecks.NativeTerminalShiftPaging();
    return 0;
}
if (only == "native-terminal-meta-letter")
{
    ChatControlChecks.NativeTerminalMetaLetter();
    return 0;
}
if (only == "native-terminal-meta-letter-retirement")
{
    ChatControlChecks.NativeTerminalMetaLetter(verifyRetirement: true);
    return 0;
}
if (only == "native-terminal-function-keys")
{
    ChatControlChecks.NativeTerminalFunctionKeys();
    return 0;
}
if (only == "native-terminal-alt-vertical")
{
    ChatControlChecks.NativeTerminalAltVertical();
    return 0;
}
if (only == "native-terminal-control-vertical-retirement")
{
    ChatControlChecks.NativeTerminalControlVerticalRetirement();
    return 0;
}
if (only == "native-terminal-shift-tab")
{
    ChatControlChecks.NativeTerminalShiftTab();
    return 0;
}
if (only == "native-terminal-select-all-shortcut")
{
    ChatControlChecks.NativeTerminalSelectAllShortcut();
    ChatControlChecks.NativeInspectorTerminalSplitCycle(checkSelectAllShortcut: true);
    return 0;
}
if (only == "native-terminal-application-keypad")
{
    ChatControlChecks.NativeTerminalApplicationKeypad();
    return 0;
}
if (only == "native-terminal-normal-navigation")
{
    ChatControlChecks.NativeTerminalNormalNavigation();
    return 0;
}
if (only == "native-terminal-home-end")
{
    ChatControlChecks.NativeTerminalHomeEnd();
    return 0;
}
if (only == "native-terminal-plain-insert")
{
    ChatControlChecks.NativeTerminalPlainInsert();
    return 0;
}
if (only == "native-terminal-insert-copy-routing")
{
    ChatControlChecks.NativeTerminalInsertCopyRouting();
    return 0;
}
if (only == "native-terminal-combining-cell")
{
    ChatControlChecks.NativeTerminalPhysicalCopy(combining: true);
    return 0;
}
if (only == "native-terminal-physical-copy")
{
    ChatControlChecks.NativeTerminalPhysicalCopy();
    return 0;
}
if (only == "native-startup-paste-attachment")
{
    ChatControlChecks.NativeStartupPasteAttachment();
    return 0;
}
if (only == "native-terminal-acknowledged-paste-order")
{
    ChatControlChecks.NativeTerminalAcknowledgedPasteOrder();
    return 0;
}
if (only == "native-interrupted-paste")
{
    ChatControlChecks.NativeInterruptedPaste();
    return 0;
}
if (only == "native-cancel-writing-bracketed-paste")
{
    ChatControlChecks.NativeCancelWritingBracketedPaste();
    return 0;
}
if (only == "native-project-provider-override-checkouts")
{
    ChatControlChecks.NativeProjectProviderOverrideCheckouts();
    return 0;
}
if (only == "native-project-disabled-provider-queue")
{
    ChatControlChecks.NativeProjectDisabledProviderQueue();
    return 0;
}
if (only == "native-missing-git-diff-sides")
{
    ChatControlChecks.MissingGitDiffSides();
    return 0;
}
if (only == "native-sidebar-park")
{
    ChatControlChecks.NativeSidebarPark();
    return 0;
}
if (only == "native-managed-worktree-deletion-advisory")
{
    ChatControlChecks.NativeManagedWorktreeDeletionAdvisory();
    return 0;
}
if (only == "native-sidebar-delete-reentry")
{
    ChatControlChecks.NativeSidebarDeleteReentry();
    return 0;
}
if (only == "native-sidebar-bulk-fallback-frozen-278")
{
    ChatControlChecks.NativeSidebarBulkFallbackFrozen278();
    return 0;
}
if (only == "native-sidebar-delete-fallback")
{
    ChatControlChecks.NativeSidebarDeleteFallback();
    Console.WriteLine("native sidebar delete fallback regression completed: existing native assertions returned");
    return 0;
}
if (only == "native-thread-schedule-deletion")
{
    ChatControlChecks.ScheduleConversationDeletion();
    Console.WriteLine("native thread schedule deletion regression completed: existing native assertions returned");
    return 0;
}
if (only == "native-terminal-inline-reference")
{
    ChatControlChecks.NativeTerminalInlineReference();
    return 0;
}
if (only == "native-terminal-draft-reference")
{
    ChatControlChecks.TerminalDraftReference();
    return 0;
}
if (only == "native-thread-panel-shortcut")
{
    ChatControlChecks.NativeThreadPanelShortcut();
    return 0;
}
if (only == "native-drawer-keybindings")
{
    ChatControlChecks.NativeDrawerKeybindings();
    return 0;
}
if (only == "native-drawer-entry")
{
    ChatControlChecks.NativeDrawerEntry();
    return 0;
}
if (only == "native-drawer-target")
{
    ChatControlChecks.NativeDrawerTarget();
    return 0;
}
if (only == "native-closed-drawer-focus-fallback")
{
    ChatControlChecks.NativeClosedDrawerFocusFallback();
    Console.WriteLine("Native existing closed drawer focus regression completed.");
    return 0;
}
if (only == "native-owned-side-reply-focus")
{
    ChatControlChecks.NativeOwnedSideReplyFocus();
    return 0;
}
if (only == "native-side-citation")
{
    ChatControlChecks.NativeSideCitation();
    return 0;
}
if (only == "native-side-reply-keys")
{
    ChatControlChecks.NativeSideReplyKeys();
    Console.WriteLine("native side reply key regression completed: existing native assertions returned");
    return 0;
}
if (only == "native-configured-side-model-picker")
{
    ChatControlChecks.NativeConfiguredSideModelPicker();
    return 0;
}
if (only == "native-side-model-picker")
{
    ChatControlChecks.NativeSideModelPicker();
    return 0;
}
if (only == "native-side-queued-remove")
{
    ChatControlChecks.NativeSideQueuedRemove();
    return 0;
}
if (only == "native-side-durable-queued-bubble")
{
    ChatControlChecks.NativeSideDurableQueuedBubble();
    return 0;
}
if (only == "native-side-chat-inheritance")
{
    ChatControlChecks.SideChatInheritance();
    return 0;
}
if (only == "native-queue-footer-busy")
{
    ChatControlChecks.NativeQueueFooterBusy();
    return 0;
}
if (only == "native-queue-footer-cancellation")
{
    ChatControlChecks.NativeQueueFooterCancellation();
    return 0;
}
if (only == "native-queue-bubble")
{
    ChatControlChecks.NativeQueueBubble();
    return 0;
}
if (only == "native-queue-guide")
{
    ChatControlChecks.NativeQueueGuide();
    return 0;
}
if (only == "native-queued-edit-starts-away")
{
    ChatControlChecks.NativeQueuedEditStartsAway();
    return 0;
}
if (only == "native-queued-edit-returns-before-ack")
{
    ChatControlChecks.NativeQueuedEditReturnsBeforeAck();
    return 0;
}
if (only == "native-queued-model-pick")
{
    ChatControlChecks.NativeQueuedModelPick();
    return 0;
}
if (only == "native-queued-edit-return")
{
    ChatControlChecks.NativeQueuedEditReturn();
    return 0;
}

if (only == "native-queued-edit-save-focus")
{
    ChatControlChecks.NativeQueuedEditSaveFocus();
    return 0;
}
if (only == "native-queued-edit-provider-route")
{
    ChatControlChecks.NativeQueuedEditProviderRoute();
    return 0;
}
if (only == "native-thread-details-own-published-ref-pr")
{
    ChatControlChecks.ThreadDetailsOwnPublishedRefPr();
    return 0;
}
if (only == "native-thread-details-fix-pr-checks")
{
    ChatControlChecks.NativeThreadDetailsFixPullRequestChecks();
    return 0;
}
if (only == "native-thread-details-current-pr")
{
    ChatControlChecks.ThreadDetailsCurrentPr();
    return 0;
}
if (only == "native-scheduled-webhook-trigger-placement")
{
    ChatControlChecks.NativeScheduledWebhookTriggerPlacement(args.Contains("--dark", StringComparer.Ordinal));
    return 0;
}

if (only == "native-scheduled-weekday")
{
    ChatControlChecks.NativeScheduledWeekday();
    return 0;
}
if (only == "native-scheduled-interval")
{
    ChatControlChecks.NativeScheduledInterval();
    return 0;
}
if (only == "native-scheduled-interval-labels")
{
    ChatControlChecks.NativeScheduledIntervalLabels();
    return 0;
}
if (only == "native-scheduled-reasoning-effort")
{
    ChatControlChecks.ScheduledReasoningEffort();
    return 0;
}
if (only == "native-inline-interpreter43")
{
    await ChatControlChecks.NativeInlineInterpreter43(args.Contains("--dark", StringComparer.Ordinal));
    return 0;
}
if (only == "native-inline-interpreter43-lexical")
{
    ChatControlChecks.NativeInlineInterpreter43Lexical();
    return 0;
}
if (only == "native-inline-interpreter43-regressions")
{
    ChatControlChecks.NativeInlineInterpreter43Regressions();
    return 0;
}
if (only == "native-login-python-wrapper99-lexical")
{
    ChatControlChecks.NativeLoginPythonWrapper99Lexical();
    return 0;
}
if (only == "native-login-python-wrapper99")
{
    await ChatControlChecks.NativeLoginPythonWrapper99(args.Contains("--dark", StringComparer.Ordinal));
    return 0;
}
if (only == "native-login-wrapper29")
{
    await ChatControlChecks.NativeLoginWrapper29(args.Contains("--dark", StringComparer.Ordinal));
    return 0;
}
if (only == "native-login-wrapper29-lexical")
{
    ChatControlChecks.NativeLoginWrapper29Lexical();
    return 0;
}
if (only == "native-files-failed-refresh200")
{
    ChatControlChecks.NativeFilesFailedRefresh200();
    return 0;
}
if (only == "native-files-failed-refresh200-guards")
{
    ChatControlChecks.NativeFilesFailedRefresh200Guards();
    return 0;
}
if (only == "native-recorded-compaction-context43")
{
    ChatControlChecks.NativeRecordedCompactionContext43();
    return 0;
}
if (only == "native-recorded-compaction-context43-typed")
{
    ChatControlChecks.NativeRecordedCompactionContext43Typed();
    return 0;
}
if (only == "native-files-inline-math430")
{
    ChatControlChecks.NativeFilesInlineMath430();
    return 0;
}
if (only == "native-files-inline-math430-direct")
{
    ChatControlChecks.NativeFilesInlineMath430Direct();
    return 0;
}
if (only == "native-files-inline-math430-regressions")
{
    ChatControlChecks.NativeFilesInlineMath430Regressions();
    return 0;
}
if (only == "native-recorded-compaction-fork43")
{
    ChatControlChecks.NativeRecordedCompactionForkProvenance43();
    return 0;
}
if (only == "native-docx-alias136")
{
    ChatControlChecks.NativeDocxAlias136();
    return 0;
}
if (only == "native-files-math-off-table-footnotes522")
{
    ChatControlChecks.NativeFilesMathOffTableFootnotes522();
    return 0;
}
if (only == "native-files-math-off-table-footnotes522-direct")
{
    ChatControlChecks.NativeFilesMathOffTableFootnotes522Direct();
    return 0;
}
if (only == "native-unpin-undo-state-retirement")
{
    ChatControlChecks.NativeUnpinUndoStateRetirement();
    return 0;
}
if (only == "native-unpin-undo-shortcut")
{
    ChatControlChecks.NativeUnpinUndoShortcut();
    return 0;
}
if (only == "native-unpin-undo-shortcut-boundaries")
{
    ChatControlChecks.NativeUnpinUndoShortcutBoundaries();
    return 0;
}
if (only == "native-archive-undo-shortcut")
{
    ChatControlChecks.NativeArchiveUndoShortcut();
    return 0;
}
if (only == "native-sidebar-single-snooze-undo")
{
    ChatControlChecks.NativeSidebarSingleSnoozeUndo();
    return 0;
}
if (only == "native-sidebar-bulk-snooze")
{
    ChatControlChecks.NativeSidebarBulkSnooze();
    return 0;
}
if (only == "native-sidebar-bulk-settle-undo")
{
    ChatControlChecks.NativeSidebarBulkSettle();
    return 0;
}
if (only == "native-sidebar-passive-settle-undo")
{
    ChatControlChecks.NativeSidebarPassiveSettleUndo();
    return 0;
}
if (only == "native-sidebar-pending-question-snooze")
{
    ChatControlChecks.NativeSidebarPendingQuestionSnooze();
    return 0;
}
if (only == "native-snooze-preset-order253")
{
    ChatControlChecks.NativeSnoozePresetOrder253();
    return 0;
}
if (only == "native-sidebar-snooze-presets")
{
    ChatControlChecks.NativeSidebarSnoozePresets();
    return 0;
}
if (only == "native-reviewed-transcript-attachment")
{
    ChatControlChecks.NativeReviewedTranscriptAttachment();
    return 0;
}
if (only == "native-sidebar-archive-undo")
{
    ChatControlChecks.NativeSidebarArchiveUndo();
    return 0;
}
if (only == "native-transcript-selection-escape")
{
    ChatControlChecks.NativeTranscriptSelectionEscape();
    return 0;
}
if (only == "native-escape-sidebar-batch")
{
    ChatControlChecks.NativeEscapeSidebarBatch();
    return 0;
}
if (only == "native-remote-only-worktree-changes-base")
{
    ChatControlChecks.NativeRemoteOnlyWorktreeChangesBase();
    return 0;
}
if (only == "native-recorded-branch-changes")
{
    ChatControlChecks.NativeRecordedBranchChanges();
    return 0;
}
if (only == "native-configured-changes-base")
{
    ChatControlChecks.ConfiguredChangesBase();
    return 0;
}
if (only == "native-moved-draft-workspace")
{
    ChatControlChecks.MovedDraftWorkspace();
    return 0;
}
if (only == "native-provider-instance-retirement")
{
    ChatControlChecks.NativeProviderInstanceRetirement();
    return 0;
}
if (only == "native-remote-editor-visit")
{
    ChatControlChecks.NativeRemoteEditorVisit();
    return 0;
}
if (only == "native-bound-ssh-file-editor")
{
    ChatControlChecks.NativeBoundSshFileEditor();
    return 0;
}
if (only == "native-explicit-ssh-workspace-editor")
{
    ChatControlChecks.NativeExplicitSshWorkspaceEditor();
    return 0;
}
if (only == "native-branch-history")
{
    ChatControlChecks.NativeBranchHistory();
    return 0;
}
if (only == "native-claude-guide-stop")
{
    ChatControlChecks.NativeClaudeGuideStop();
    return 0;
}
if (only == "native-source-review-note-ime-escape")
{
    ChatControlChecks.NativeSourceReviewNoteImeEscape();
    return 0;
}
if (only == "native-file-review-copy")
{
    ChatControlChecks.NativeFileReviewCopy();
    Console.WriteLine("native file review copy regression completed: existing native assertions returned");
    return 0;
}
if (only == "native-pending-file-copy")
{
    ChatControlChecks.NativePendingFileCopy();
    return 0;
}
if (only == "native-thread-find-active-viewport")
{
    ChatControlChecks.NativeThreadFindActiveViewport();
    return 0;
}
if (only == "native-thread-find-themed-highlight")
{
    ChatControlChecks.NativeThreadFindThemedHighlight();
    return 0;
}
if (only == "native-thread-find-deferred-focus")
{
    ChatControlChecks.NativeThreadFindDeferredFocus();
    return 0;
}
if (only == "native-thread-find-modal-routes")
{
    ChatControlChecks.NativeThreadFindModalRoutes();
    return 0;
}
if (only == "native-inspector-source-find")
{
    ChatControlChecks.NativeInspectorSourceFind();
    return 0;
}
if (only == "native-inspector-source-find-case")
{
    ChatControlChecks.NativeInspectorSourceFindCase();
    Console.WriteLine("native inspector source Find case regression completed: existing native assertions returned");
    return 0;
}
if (only == "native-observed-source-find-retention")
{
    ChatControlChecks.NativeObservedSourceFindRetention();
    return 0;
}
if (only == "native-inspector-source-observed-append")
{
    ChatControlChecks.NativeInspectorSourceObservedAppend();
    return 0;
}
if (only == "native-inspector-source-find-buttons")
{
    ChatControlChecks.NativeInspectorSourceFindButtons();
    return 0;
}
if (only == "native-inspector-source-find-navigation")
{
    ChatControlChecks.NativeInspectorSourceFindNavigation();
    Console.WriteLine("native inspector source Find navigation regression completed: existing native assertions returned");
    return 0;
}
if (only == "native-inspector-source-selection")
{
    ChatControlChecks.NativeInspectorSourceSelection();
    return 0;
}
if (only == "native-inspector-selection-copy-regression")
{
    ChatControlChecks.NativeInspectorCopyRegression();
    return 0;
}
if (only == "native-inspector-four-digit-source-range-review")
{
    ChatControlChecks.NativeInspectorSourceRangeReview(large: true, fourDigit: true);
    return 0;
}
if (only == "native-inspector-large-source-range-review")
{
    ChatControlChecks.NativeInspectorSourceRangeReview(large: true);
    return 0;
}
if (only == "native-inspector-source-range-review")
{
    ChatControlChecks.NativeInspectorSourceRangeReview();
    return 0;
}
if (only == "native-inspector-source-line-review")
{
    ChatControlChecks.NativeInspectorSourceLineReview();
    return 0;
}
if (only == "native-inspector-source-wrap-physical-bar")
{
    ChatControlChecks.NativeInspectorSourceWrapPhysicalBar();
    return 0;
}
if (only == "native-observed-source-wrap-retention")
{
    ChatControlChecks.NativeObservedSourceWrapRetention();
    return 0;
}
if (only == "native-inspector-java-source-syntax")
{
    ChatControlChecks.NativeInspectorJavaSourceSyntax();
    return 0;
}
if (only == "native-inspector-csharp-source-syntax")
{
    ChatControlChecks.NativeInspectorCSharpSourceSyntax();
    return 0;
}
if (only == "native-inspector-source-syntax-drag")
{
    ChatControlChecks.NativeInspectorSourceSyntaxDrag();
    return 0;
}
if (only == "native-inspector-source-syntax")
{
    ChatControlChecks.NativeInspectorSourceSyntax();
    return 0;
}
if (only == "native-inspector-source-wrap")
{
    ChatControlChecks.NativeInspectorSourceWrap();
    return 0;
}
if (only == "native-inspector-source-viewport")
{
    ChatControlChecks.NativeInspectorSourceViewport();
    return 0;
}
if (only == "native-linear-issue-links")
{
    await ChatControlChecks.NativeLinearIssueLinks();
    return 0;
}
if (only == "native-package-links")
{
    ChatControlChecks.NativePackageLinks();
    return 0;
}
if (only == "native-readonly-citation-center")
{
    ChatControlChecks.NativeReadOnlyCitationCenter();
    return 0;
}
if (only == "native-visible-file-regex")
{
    ChatControlChecks.NativeVisibleFileRegex();
    return 0;
}
if (only == "native-visible-file-contents")
{
    ChatControlChecks.NativeVisibleFileContents();
    return 0;
}
if (only == "native-visible-file-counts")
{
    ChatControlChecks.NativeVisibleFileCounts();
    return 0;
}
if (only == "native-visible-file-legacy-ranges")
{
    ChatControlChecks.NativeVisibleFileLegacyRanges();
    return 0;
}
if (only == "native-visible-file-literal-options")
{
    ChatControlChecks.NativeVisibleFileLiteralOptions();
    return 0;
}
if (only == "native-inspector-host-file-location")
{
    ChatControlChecks.NativeInspectorHostFileLocation();
    return 0;
}
if (only == "native-files-browse-loaded-siblings")
{
    ChatControlChecks.NativeFilesBrowseLoadedSiblings();
    return 0;
}
if (only == "native-files-reveal-source")
{
    ChatControlChecks.NativeFilesRevealSource();
    return 0;
}
if (only == "native-project-content-shortcut")
{
    ChatControlChecks.NativeProjectContentShortcut();
    return 0;
}
if (only == "native-project-content-ime-enter")
{
    ChatControlChecks.NativeProjectContentSearch(checkComposition: true);
    return 0;
}
if (only == "native-project-content-regex")
{
    ChatControlChecks.NativeProjectContentSearch(checkRegex: true);
    return 0;
}
if (only == "native-project-content-legacy-ranges")
{
    ChatControlChecks.NativeProjectContentSearch(checkLegacy: true);
    return 0;
}
if (only == "native-project-content-unicode-capitals")
{
    ChatControlChecks.NativeProjectContentSearch(checkUnicodeCapitals: true);
    return 0;
}
if (only == "native-project-content-search-file-cap")
{
    ChatControlChecks.NativeProjectContentSearch(checkFileCap: true);
    return 0;
}
if (only == "native-project-content-frozen-git-ignore")
{
    ChatControlChecks.NativeProjectContentFrozenGitIgnore();
    return 0;
}
if (only == "native-project-content-git-ignore")
{
    ChatControlChecks.NativeProjectContentSearch(checkGitIgnore: true);
    Console.WriteLine("Native project content Git ignore regression completed: existing native assertions returned");
    return 0;
}
if (only == "native-files-content-denial-118")
{
    ChatControlChecks.NativeFilesContentDenial118();
    return 0;
}
if (only == "native-files-content-denial-118-guards")
{
    ChatControlChecks.NativeFilesContentDenial118Guards();
    return 0;
}
if (only == "native-project-content-search")
{
    ChatControlChecks.NativeProjectContentSearch();
    return 0;
}
if (only == "native-project-content-rejected-ignore")
{
    ChatControlChecks.NativeProjectContentRejectedIgnore();
    return 0;
}
if (only == "native-project-content-anchored-ignore")
{
    ChatControlChecks.NativeProjectContentAnchoredIgnore();
    return 0;
}
if (only == "native-project-content-ascii-wildcard-ignore")
{
    ChatControlChecks.NativeProjectContentAsciiWildcardIgnore();
    return 0;
}
if (only == "native-project-content-root-ignore")
{
    ChatControlChecks.NativeProjectContentRootIgnore();
    return 0;
}
if (only == "native-project-content-extension")
{
    ChatControlChecks.NativeProjectContentExtension();
    return 0;
}
if (only == "plan-anchor-budget")
{
    ChatControlChecks.PlanAnchorBudget();
    return 0;
}
if (only == "native-files-path-tooltip-selection")
{
    ChatControlChecks.NativeFilesPathTooltipSelection();
    return 0;
}
if (only == "native-fuzzy-file-name-highlights")
{
    ChatControlChecks.NativeFuzzyFileNameHighlights();
    return 0;
}
if (only == "native-file-tree-search-projection")
{
    ChatControlChecks.NativeFileTreeSearchProjection();
    return 0;
}
if (only == "native-file-tree-cold-ancestor")
{
    ChatControlChecks.NativeFileTreeColdAncestor();
    return 0;
}
if (only == "native-fork-repository-identity")
{
    ChatControlChecks.NativeForkRepositoryIdentity();
    return 0;
}
if (only == "native-feature-branch-name-suggestion")
{
    ChatControlChecks.NativeFeatureBranchNameSuggestion();
    return 0;
}
if (only == "native-rename-local-branch")
{
    ChatControlChecks.NativeRenameLocalBranch();
    return 0;
}
if (only == "native-create-local-branch")
{
    ChatControlChecks.NativeCreateBranch();
    return 0;
}
if (only == "native-files-pending-refresh")
{
    ChatControlChecks.NativeFilesPendingRefresh();
    return 0;
}
if (only == "native-files-folder-loading")
{
    ChatControlChecks.NativeFilesFolderLoading();
    return 0;
}
if (only == "native-files-folder-retry")
{
    ChatControlChecks.NativeFilesFolderRetry();
    return 0;
}
if (only == "native-files-refresh-retains-over-budget-folder")
{
    ChatControlChecks.NativeFilesRefreshRetainsOverBudgetFolder();
    return 0;
}
if (only == "native-files-leaf-rename-refresh")
{
    ChatControlChecks.NativeFilesLeafRenameRefresh();
    return 0;
}
if (only == "native-files-refresh-multi-removal")
{
    ChatControlChecks.NativeFilesRefreshMultiRemoval();
    return 0;
}
if (only == "native-files-refresh-prunes-subtree")
{
    ChatControlChecks.NativeFilesRefreshPrunesSubtree();
    return 0;
}
if (only == "native-files-refresh-search-cap")
{
    ChatControlChecks.NativeFilesRefreshSearchCap();
    return 0;
}
if (only == "native-files-owned-edit-refresh")
{
    ChatControlChecks.NativeFilesOwnedEditRefresh();
    return 0;
}
if (only == "native-files-sibling-addition-plan")
{
    ChatControlChecks.NativeFilesSiblingAdditionPlan();
    return 0;
}
if (only == "native-files-refresh-single-folder-disjoint")
{
    ChatControlChecks.NativeFilesRefreshSingleFolderDisjoint();
    return 0;
}
if (only == "native-files-refresh-sibling-additions")
{
    ChatControlChecks.NativeFilesRefreshSiblingAdditions();
    return 0;
}
if (only == "native-files-refresh-retains-expanded-rows")
{
    ChatControlChecks.NativeFilesRefreshRetainsExpandedRows();
    return 0;
}
if (only == "native-files-ignore-decoration")
{
    ChatControlChecks.NativeFilesIgnoreDecoration();
    return 0;
}
if (only == "native-markdown-relative-image")
{
    ChatControlChecks.NativeMarkdownRelativeImage();
    return 0;
}
if (only == "native-files-passive-reference")
{
    ChatControlChecks.NativeFilesPassiveReferences();
    return 0;
}
if (only == "native-files-duplicate-footnote")
{
    ChatControlChecks.NativeFilesDuplicateFootnote();
    return 0;
}
if (only == "native-files-markdown-list-bidi")
{
    ChatControlChecks.NativeFilesMarkdownListBidi();
    return 0;
}
if (only == "native-rendered-markdown-find-ime")
{
    ChatControlChecks.NativeRenderedMarkdownFindIme();
    return 0;
}
if (only == "native-rendered-markdown-find")
{
    ChatControlChecks.NativeRenderedMarkdownFind();
    Console.WriteLine("native rendered Markdown Find pointer regression completed: existing native assertions returned");
    return 0;
}
if (only == "native-inline-review-input-send-isolation")
{
    ChatControlChecks.NativeInlineReviewInputSendIsolation();
    return 0;
}
if (only == "native-inspector-file-input-send-isolation")
{
    ChatControlChecks.NativeInspectorFileInputSendIsolation();
    return 0;
}
if (only == "native-inspector-editor-find")
{
    ChatControlChecks.NativeInspectorEditorFind();
    return 0;
}
if (only == "native-inspector-find-routing")
{
    ChatControlChecks.NativeInspectorFindRouting();
    return 0;
}
if (only == "native-origin-branch-deduplication")
{
    ChatControlChecks.NativeRemoteBranchSwitch(duplicatePickerOnly: true);
    return 0;
}
if (only == "native-return-to-main-checkout")
{
    ChatControlChecks.NativeReturnToMainCheckout();
    return 0;
}
if (only == "native-worktree-branch-path")
{
    ChatControlChecks.NativeWorktreeBranchPath();
    return 0;
}
if (only == "native-local-branch-occupancy")
{
    ChatControlChecks.NativeBranchOccupancy();
    return 0;
}
if (only == "native-remote-branch-switch")
{
    ChatControlChecks.NativeRemoteBranchSwitch();
    return 0;
}
if (only == "native-claude-user-skills-attachment")
{
    ChatControlChecks.NativeClaudeUserSkillsWithAttachment();
    return 0;
}
if (only == "native-unborn-tracking-status")
{
    ChatControlChecks.UnbornTrackingStatus();
    return 0;
}
if (only == "native-composer-stash-delete-chord")
{
    ChatControlChecks.NativeComposerStashKeyboard(verifyDeleteChord: true);
    return 0;
}
if (only == "native-composer-stash-keyboard")
{
    ChatControlChecks.NativeComposerStashKeyboard();
    return 0;
}
if (only == "native-codex-async-choice")
{
    ChatControlChecks.NativeCodexAsyncChoice();
    return 0;
}
if (only == "native-watch-signoff")
{
    ChatControlChecks.NativeWatchSignoff();
    return 0;
}
if (only == "native-hide-successful-tools")
{
    ChatControlChecks.NativeHideSuccessfulTools();
    Console.WriteLine("Native hide successful tools regression completed.");
    return 0;
}
if (only == "native-stream-without-completion")
{
    ChatControlChecks.NativeStreamWithoutCompletion();
    return 0;
}
if (only == "native-collapsed-latest-compaction")
{
    ChatControlChecks.NativeCollapsedLatestCompaction();
    return 0;
}
if (only == "native-codex-live-compaction")
{
    ChatControlChecks.NativeCodexLiveCompaction();
    Console.WriteLine("Native Codex live compaction regression completed.");
    return 0;
}
if (only == "native-explicit-compaction-followup")
{
    ChatControlChecks.NativeExplicitCompactionFollowUp();
    return 0;
}
if (only == "native-ods-rectangular-merges")
{
    await ChatControlChecks.NativeOdsRectangularMerges();
    return 0;
}
if (only == "native-git-option-like-ref-refusal")
{
    ChatControlChecks.NativeGitOptionLikeRefRefusal();
    return 0;
}
if (only == "native-sidebar-group-rank-transaction")
{
    ChatControlChecks.NativeSidebarGroupRankTransaction();
    return 0;
}
if (only == "native-git-repository-after-negative")
{
    ChatControlChecks.NativeGitRepositoryAfterNegativeObservation();
    return 0;
}
if (only == "native-ods-whole-sheet-copy")
{
    ChatControlChecks.NativeOdsWholeSheetCopy();
    return 0;
}
if (only == "native-ods-horizontal-merges")
{
    await ChatControlChecks.NativeOdsHorizontalMerges();
    return 0;
}
if (only == "native-ods-repeated-grid")
{
    await ChatControlChecks.NativeOdsRepeatedGrid();
    return 0;
}
if (only == "native-ods-readonly-grid")
{
    await ChatControlChecks.NativeOdsReadOnlyGrid();
    return 0;
}
if (only == "native-xlsx-sheet-grid-retention")
{
    await ChatControlChecks.NativeXlsxSheetGridRetention();
    return 0;
}
if (only == "native-xlsx-sheet-grid-boundaries")
{
    await ChatControlChecks.NativeXlsxSheetGridBoundaries();
    return 0;
}
if (only == "native-xlsx-merged-edge-ctrl-right-128")
{
    ChatControlChecks.NativeXlsxMergedEdgeCtrlRight128();
    return 0;
}
if (only == "native-xlsx-merged-edge-ctrl-right-128-guards")
{
    ChatControlChecks.NativeXlsxMergedEdgeCtrlRight128Guards();
    return 0;
}
if (only == "native-xlsx-grid-jump")
{
    await ChatControlChecks.NativeXlsxGridJump();
    return 0;
}
if (only == "native-xlsx-merge-contraction")
{
    ChatControlChecks.NativeXlsxMergeContraction();
    return 0;
}
if (only == "native-xlsx-grid-rectangle")
{
    await ChatControlChecks.NativeXlsxGridRectangle();
    return 0;
}
if (only == "native-xlsx-grid-range")
{
    await ChatControlChecks.NativeXlsxGridRange();
    return 0;
}
if (only == "native-local-issue-thread-picker-selection")
{
    ChatControlChecks.NativeLocalIssueThreadPickerSelection();
    return 0;
}
if (only == "native-local-issue-thread-picker")
{
    ChatControlChecks.NativeLocalIssueThreadPicker();
    return 0;
}

if (only == "native-xlsx-grid-selection")
{
    await ChatControlChecks.NativeXlsxGridSelection();
    return 0;
}
if (only == "native-pptx-slide-text")
{
    ChatControlChecks.NativePptxSlideText();
    return 0;
}
if (only == "native-pptx-slide-refusal")
{
    ChatControlChecks.NativePptxSlideRefusal();
    return 0;
}
if (only == "native-odt-png-output")
{
    ChatControlChecks.NativeOdtPngOutput();
    return 0;
}
if (only == "native-epub-png-output")
{
    ChatControlChecks.NativeEpubPngOutput();
    return 0;
}
if (only == "native-epub-chapters")
{
    ChatControlChecks.NativeEpubChapterNavigation();
    return 0;
}
if (only == "native-stop-hover")
{
    ChatControlChecks.NativeCodexLiveCompaction(hoverStop: true);
    return 0;
}
if (only == "native-codex-mcp-startup")
{
    ChatControlChecks.NativeCodexMcpStartup();
    return 0;
}
if (only == "native-explicit-codex-stop")
{
    ChatControlChecks.NativeExplicitCodexStop();
    return 0;
}
if (only == "native-local-project-conflict")
{
    ChatControlChecks.NativeLocalProjectConflict();
    return 0;
}
if (only == "native-clone-local-destination-names")
{
    ChatControlChecks.NativeCloneShorthand(padded: false, localDestinationNames: true);
    return 0;
}
if (only == "native-azure-clone-review")
{
    ChatControlChecks.NativeAzureCloneReview();
    return 0;
}
if (only is "native-clone-shorthand" or "native-clone-shorthand-trim")
{
    ChatControlChecks.NativeCloneShorthand(padded: only == "native-clone-shorthand-trim");
    return 0;
}
if (only == "native-clone-destination-reservation")
{
    ChatControlChecks.NativeCloneDestinationReservation();
    return 0;
}
if (only is "native-clone-progress" or "native-clone-parents")
{
    ChatControlChecks.NativeCloneProgress(missingParents: only == "native-clone-parents");
    Console.WriteLine("native clone progress regression accepted: real local checkout, safe failure and registration");
    return 0;
}
if (only == "native-desktop-startup-recovery")
{
    ChatControlChecks.DesktopStartupRecovery();
    return 0;
}
if (only == "native-desktop-startup-incompatible")
{
    ChatControlChecks.DesktopStartupIncompatible();
    return 0;
}
if (only == "native-claude-explicit-compact")
{
    ChatControlChecks.NativeClaudeResumeContextOwner(testCompact: true);
    return 0;
}
if (only == "native-context-tokens")
{
    ChatControlChecks.NativeContextTokens();
    return 0;
}
if (only == "native-claude-resume-context-owner")
{
    ChatControlChecks.NativeClaudeResumeContextOwner();
    return 0;
}
if (only == "native-composer-send-remaps")
{
    ChatControlChecks.NativeComposerSendRemaps();
    return 0;
}
if (only == "native-draft-background-shortcut")
{
    ChatControlChecks.NativeDraftBackgroundShortcut();
    return 0;
}
if (only == "native-sidebar-long-citation-preview")
{
    ChatControlChecks.NativeSidebarLongCitationPreview();
    return 0;
}
if (only == "native-sidebar-project-draft-preview")
{
    ChatControlChecks.NativeSidebarProjectDraftPreview();
    return 0;
}
if (only == "native-sidebar-quick-modifier")
{
    ChatControlChecks.NativeSidebarQuickModifier();
    return 0;
}
if (only == "native-sidebar-numbered-draft")
{
    ChatControlChecks.NativeSidebarNumberedDraft();
    Console.WriteLine("Native existing sidebar numbered draft regressions completed.");
    return 0;
}
if (only == "native-thread-branch-mismatch")
{
    ChatControlChecks.NativeThreadBranchMismatch();
    return 0;
}
if (only == "native-selected-commit-rename-path-collision")
{
    ChatControlChecks.NativeSelectedCommitRenamePathCollision();
    return 0;
}
if (only == "native-committed-branch-changes")
{
    ChatControlChecks.NativeCommittedBranchChanges();
    return 0;
}
if (only == "native-selected-commit-review")
{
    ChatControlChecks.NativeSelectedCommitReview();
    return 0;
}
if (only == "native-terminal-foreground-command")
{
    ChatControlChecks.NativeForegroundCommand();
    return 0;
}
if (only == "native-drawer-session-menu")
{
    ChatControlChecks.NativeDrawerSessionMenu();
    return 0;
}
if (only == "native-nearest-drawer-terminal-exit")
{
    ChatControlChecks.NativeNearestDrawerTerminalExit();
    return 0;
}
if (only == "native-drawer-terminal-exit-owner")
{
    ChatControlChecks.DrawerTerminalExitOwner();
    return 0;
}
if (only == "native-terminal-cursor-blink")
{
    ChatControlChecks.NativeTerminalCursorBlink();
    return 0;
}
if (only == "native-terminal-cursor-resume")
{
    ChatControlChecks.NativeTerminalCursorResume();
    return 0;
}
if (only == "native-terminal-tracked-sgr-wheel")
{
    ChatControlChecks.NativeTerminalTrackedSgrWheel();
    return 0;
}
if (only == "native-terminal-alternate-wheel")
{
    ChatControlChecks.NativeTerminalAlternateWheel();
    return 0;
}
if (only == "native-terminal-fractional-wheel")
{
    ChatControlChecks.TerminalFractionalWheel();
    Console.WriteLine("Native existing terminal fractional wheel regression completed.");
    return 0;
}
if (only == "native-terminal-stationary-triple")
{
    ChatControlChecks.NativeTerminalStationaryTriple();
    return 0;
}
if (only == "native-terminal-word-drag")
{
    ChatControlChecks.NativeTerminalWordDrag();
    return 0;
}
if (only == "native-terminal-selection-scroll-drag")
{
    ChatControlChecks.TerminalSelectionScrollDrag();
    Console.WriteLine("native terminal selection scroll drag accepted: existing row anchoring across output");
    return 0;
}
if (only == "native-terminal-csi-line-break")
{
    ChatControlChecks.NativeTerminalCsiLineBreak();
    return 0;
}
if (only == "native-terminal-scrollback-bar")
{
    ChatControlChecks.NativeInspectorTerminalSplitCycle(checkScrollBar: true);
    return 0;
}
if (only == "native-inspector-terminal-pane-labels")
{
    ChatControlChecks.NativeInspectorTerminalSplitCycle(checkLabels: true);
    return 0;
}
if (only == "native-drawer-single-tab-cycle20")
{
    ChatControlChecks.NativeDrawerSingleTabCycle20();
    return 0;
}
if (only == "native-drawer-split-cycle")
{
    ChatControlChecks.NativeDrawerSplitCycle();
    return 0;
}
if (only == "native-inspector-terminal-split-cycle")
{
    ChatControlChecks.NativeInspectorTerminalSplitCycle();
    return 0;
}
if (only == "native-terminal-frozen-faint-inverse-189")
{
    ChatControlChecks.NativeTerminalFrozenFaintInverse189();
    return 0;
}
if (only == "native-terminal-frozen-faint-inverse-189-guards")
{
    ChatControlChecks.NativeTerminalFrozenFaintInverse189Guards();
    return 0;
}
if (only == "native-terminal-frozen-batching-307")
{
    ChatControlChecks.NativeTerminalFrozenBatching307();
    return 0;
}
if (only == "native-terminal-selection-redraw")
{
    ChatControlChecks.NativeTerminalSelectionRedraw();
    return 0;
}
if (only == "native-terminal-node-frame")
{
    ChatControlChecks.TerminalNodeFrame();
    return 0;
}
if (only == "native-terminal-python-frame")
{
    ChatControlChecks.TerminalPythonFrame();
    return 0;
}
if (only == "native-terminal-mixed-links")
{
    ChatControlChecks.TerminalCompilerLocation(checkMixedLinks: true);
    return 0;
}
if (only == "native-terminal-prose-address")
{
    ChatControlChecks.TerminalCompilerLocation(checkAddress: true);
    return 0;
}
if (only == "native-terminal-wrapped-web-link")
{
    ChatControlChecks.NativeTerminalWrappedWebLink();
    return 0;
}
if (only == "native-terminal-pixel-bounds")
{
    ChatControlChecks.NativeTerminalPixelBounds();
    return 0;
}
if (only == "native-terminal-pixel-mouse")
{
    ChatControlChecks.NativeTerminalMouseReporting(pixel: true);
    return 0;
}
if (only == "native-terminal-mouse-reporting")
{
    ChatControlChecks.NativeTerminalMouseReporting();
    return 0;
}
if (only == "native-terminal-sgr-extra-styles")
{
    ChatControlChecks.NativeTerminalSgrExtraStyles();
    return 0;
}
if (only == "native-terminal-frozen-palette-252")
{
    ChatControlChecks.NativeTerminalFrozenPalette252();
    return 0;
}
if (only == "native-terminal-program-display-colors")
{
    ChatControlChecks.NativeTerminalProgramDisplayColors();
    Console.WriteLine("Native terminal display color regression completed.");
    return 0;
}
if (only == "native-terminal-background-query")
{
    ChatControlChecks.NativeTerminalBackgroundQuery();
    return 0;
}
if (only == "native-terminal-emphasis-web-link")
{
    ChatControlChecks.NativeTerminalEmphasisWebLink();
    return 0;
}
if (only == "native-terminal-balanced-web-links")
{
    ChatControlChecks.NativeTerminalBalancedWebLinks();
    return 0;
}
if (only == "native-terminal-printed-web-link")
{
    ChatControlChecks.NativeTerminalPrintedWebLink();
    return 0;
}
if (only == "native-terminal-grep-fallback")
{
    ChatControlChecks.TerminalCompilerLocation(checkGrepFallback: true);
    return 0;
}
if (only == "native-terminal-location-hover")
{
    ChatControlChecks.NativeTerminalLocationHover();
    return 0;
}
if (only == "native-terminal-quoted-enoent")
{
    ChatControlChecks.TerminalCompilerLocation(checkQuotedEnoent: true);
    return 0;
}
if (only == "native-terminal-wrapped-compiler-location")
{
    ChatControlChecks.TerminalCompilerLocation(checkWrappedSource: true);
    return 0;
}
if (only == "native-terminal-printed-path-copy")
{
    ChatControlChecks.NativeTerminalPrintedPathCopy();
    return 0;
}
if (only == "native-compiler-redraw-gesture")
{
    ChatControlChecks.NativeCompilerGestureOwnership(redraw: true);
    return 0;
}
if (only == "native-compiler-modifier-gesture")
{
    ChatControlChecks.NativeCompilerGestureOwnership(redraw: false);
    return 0;
}
if (only == "native-compiler-unrelated-feed-prior-policy")
{
    ChatControlChecks.NativeCompilerGestureOwnership(redraw: false, unrelatedFeed: true, expectPreviousUnrelatedNavigation: true);
    return 0;
}
if (only == "native-compiler-unrelated-feed-gesture")
{
    ChatControlChecks.NativeCompilerGestureOwnership(redraw: false, unrelatedFeed: true);
    return 0;
}
if (only == "native-terminal-compiler-location")
{
    ChatControlChecks.TerminalCompilerLocation();
    Console.WriteLine("native terminal compiler location regression accepted: all existing assertions completed");
    return 0;
}
if (only == "native-terminal-standalone-source")
{
    ChatControlChecks.NativeTerminalStandaloneSource();
    return 0;
}
if (only == "native-draft-svg-retry")
{
    ChatControlChecks.NativeDraftSvgRetry();
    return 0;
}
if (only == "native-zip-member-png-scope")
{
    ChatControlChecks.NativeZipMemberPngScope();
    return 0;
}
if (only == "native-zip-member-png")
{
    ChatControlChecks.NativeZipMemberPng();
    return 0;
}
if (only == "native-zip-compact-tree")
{
    ChatControlChecks.NativeZipCompactTree();
    return 0;
}
if (only == "native-dmg13-bounds")
{
    ChatControlChecks.NativeDmg13Bounds();
    return 0;
}
if (only == "native-disk-image13")
{
    ChatControlChecks.NativeDiskImage13();
    return 0;
}
if (only == "native-archive-normalized-paths")
{
    ChatControlChecks.NativeArchiveNormalizedPaths();
    return 0;
}
if (only == "native-workspace-sqlite-scope")
{
    ChatControlChecks.NativeWorkspaceSqliteScope();
    return 0;
}
if (only == "native-workspace-sqlite-preview")
{
    ChatControlChecks.NativeWorkspaceSqlitePreview();
    return 0;
}
if (only == "native-sqlite-attachment-preview")
{
    ChatControlChecks.NativeSqliteAttachmentPreview();
    return 0;
}
if (only == "native-tracked-changes-before-untracked")
{
    ChatControlChecks.NativeTrackedChangesBeforeUntracked();
    return 0;
}
if (only == "native-workspace-diff-completion-rename")
{
    ChatControlChecks.NativeTrackedChangesBeforeUntracked(exerciseRename: true);
    return 0;
}
if (only == "native-markdown-attachment-inert-frozen-217")
{
    ChatControlChecks.NativeMarkdownAttachmentInertFrozen217();
    return 0;
}
if (only == "native-markdown-attachment-hard-break-frozen-292")
{
    ChatControlChecks.NativeMarkdownAttachmentHardBreakFrozen292();
    return 0;
}
if (only == "native-markdown-attachment-find")
{
    ChatControlChecks.NativeMarkdownAttachmentFind();
    return 0;
}
if (only == "native-terminal-pending-focus")
{
    ChatControlChecks.TerminalPendingFocus();
    return 0;
}
if (only == "native-claude-guide-skill-boundary")
{
    ChatControlChecks.NativeClaudeChangedModelGuide(classify: true);
    return 0;
}
if (only == "native-claude-changed-model-guide")
{
    ChatControlChecks.NativeClaudeChangedModelGuide();
    return 0;
}
if (only == "native-draft-prompt-link")
{
    ChatControlChecks.NativeDraftPromptLink();
    return 0;
}
if (only == "native-seed-open-new-prompt-draft")
{
    ChatControlChecks.SeedOpenNewPromptDraft();
    return 0;
}
if (only == "native-conversation-header-rename")
{
    ChatControlChecks.NativeConversationHeaderRename();
    return 0;
}
if (only == "native-drawer-thread-focus-return")
{
    ChatControlChecks.NativeDrawerThreadFocusReturn();
    return 0;
}
if (only == "native-terminal-focus-reporting")
{
    ChatControlChecks.NativeTerminalFocusReporting();
    return 0;
}
if (only == "native-terminal-focus")
{
    ChatControlChecks.T3NativeTerminalFocus();
    return 0;
}
if (only == "native-inspector-focus")
{
    ChatControlChecks.T3NativeInspectorFocusBoundaries();
    return 0;
}
if (only == "native-step-effort")
{
    ChatControlChecks.NativeStepEffort();
    return 0;
}
if (only == "native-picker-reasoning-bars")
{
    ChatControlChecks.T3PickerReasoningBars();
    return 0;
}
if (only == "native-running-archive-guard")
{
    ChatControlChecks.T3NativeRunningArchiveGuard();
    return 0;
}
if (only == "native-context-menu-request")
{
    ChatControlChecks.T3NativeContextMenuRequest();
    return 0;
}
if (only == "native-file-menu-presentation")
{
    ChatControlChecks.T3NativeFileMenuPresentation();
    return 0;
}
if (only == "native-recent-draft-project")
{
    ChatControlChecks.NativeRecentDraftProject();
    return 0;
}
if (only == "native-conversation-start-cold")
{
    ChatControlChecks.NativeConversationStartCold();
    return 0;
}
if (only == "native-image-only-first-message-title")
{
    ChatControlChecks.NativeImageOnlyFirstMessageTitle();
    return 0;
}
if (only == "native-conversation-start-project-card")
{
    ChatControlChecks.NativeConversationStart(checkAutomaticProjectCard: true);
    return 0;
}
if (only == "native-draft-project-menu-opening-order")
{
    ChatControlChecks.NativeDraftProjectMenuOpeningOrder();
    return 0;
}
if (only == "native-conversation-start")
{
    ChatControlChecks.NativeConversationStart();
    return 0;
}
if (only == "native-responsive-draft-project-heading")
{
    ChatControlChecks.NativeResponsiveDraftProjectHeading();
    return 0;
}
if (only == "native-work-log-shell-lookup")
{
    ChatControlChecks.NativeWorkLogShellLookup(args.Contains("--dark", StringComparer.Ordinal));
    return 0;
}
if (only == "native-work-log-redacted-zsh-display")
{
    ChatControlChecks.NativeWorkLogRedactedZshDisplay(args.Contains("--dark", StringComparer.Ordinal));
    return 0;
}
if (only == "native-work-log-multi-file-caption-711")
{
    ChatControlChecks.NativeWorkLogMultiFileCaption711();
    return 0;
}
if (only == "native-work-log-multi-file-caption-711-guards")
{
    ChatControlChecks.NativeWorkLogMultiFileCaption711Guards();
    return 0;
}
if (only == "native-work-log-preview-browser-alias")
{
    ChatControlChecks.NativeWorkLogPreviewBrowserAlias(args.Contains("--dark", StringComparer.Ordinal));
    return 0;
}
if (only == "native-work-log-json-boundaries")
{
    ChatControlChecks.NativeWorkLogJsonBoundaries(args.Contains("--dark", StringComparer.Ordinal));
    return 0;
}
if (only == "native-work-log-json-output")
{
    ChatControlChecks.NativeWorkLogJsonOutput(args.Contains("--dark", StringComparer.Ordinal));
    return 0;
}
if (only == "native-work-log-bash-display")
{
    ChatControlChecks.NativeWorkLogBashDisplay(args.Contains("--dark", StringComparer.Ordinal));
    return 0;
}
if (only == "native-palette-message-word-starts")
{
    ChatControlChecks.NativePaletteMessageWordStarts();
    return 0;
}
if (only == "native-palette-messages")
{
    ChatControlChecks.NativePaletteMessages();
    Console.WriteLine("Native palette messages regression completed.");
    return 0;
}
if (only == "native-palette-project-result")
{
    ChatControlChecks.NativePaletteProjectResult();
    return 0;
}
if (only == "native-project-folder-hidden-prefix")
{
    ChatControlChecks.NativeProjectFolderHiddenPrefix();
    return 0;
}
if (only == "native-project-folder-tab-prefix")
{
    ChatControlChecks.NativeProjectFolderTabPrefix(args.Contains("--dark", StringComparer.Ordinal));
    return 0;
}

if (only == "native-palette-project-path-description")
{
    ChatControlChecks.NativePaletteProjectPathDescription(args.Contains("--dark", StringComparer.Ordinal));
    return 0;
}
if (only == "native-palette-project-threads")
{
    ChatControlChecks.NativePaletteProjectThreads();
    return 0;
}
if (only == "native-execution-environment-pin-order")
{
    ChatControlChecks.NativeExecutionEnvironmentPinOrder();
    return 0;
}
if (only == "native-new-thread-execution-environment-default")
{
    ChatControlChecks.NativeNewThreadExecutionEnvironmentDefault();
    return 0;
}
if (only == "native-palette-mode-replacement")
{
    ChatControlChecks.NativePaletteModeReplacement();
    return 0;
}
if (only == "native-keyboard-new-conversation-project-choice")
{
    ChatControlChecks.NativeSidebarNewConversationProjectChoice(keyboard: true);
    return 0;
}
if (only == "native-sidebar-archived-only-picker")
{
    ChatControlChecks.NativeSidebarArchivedOnlyPicker();
    return 0;
}
if (only == "native-sidebar-new-conversation-project-choice")
{
    ChatControlChecks.NativeSidebarNewConversationProjectChoice();
    return 0;
}
if (only == "native-palette-scratch-thread")
{
    ChatControlChecks.NativePaletteScratchThread();
    return 0;
}
if (only == "native-palette-new-thread")
{
    ChatControlChecks.NativePaletteNewThread();
    return 0;
}
if (only == "native-palette-rank-groups-vectors")
{
    ChatControlChecks.NativePaletteRankGroupsVectors();
    return 0;
}
if (only == "native-palette-unrelated-frozen-422")
{
    ChatControlChecks.NativePaletteUnrelatedFrozen422();
    return 0;
}
if (only == "native-palette-title-typo")
{
    ChatControlChecks.NativePaletteTitleTypo();
    return 0;
}
if (only == "native-palette-oversized-query")
{
    ChatControlChecks.NativePaletteOversizedQuery();
    return 0;
}
if (only == "native-palette-triage-guards")
{
    ChatControlChecks.NativePaletteTriageGuards();
    return 0;
}
if (only == "native-palette-triage-frozen-524")
{
    ChatControlChecks.NativePaletteTriageFrozen524();
    return 0;
}
if (only == "native-palette-title-over-metadata-frozen-202")
{
    ChatControlChecks.NativePaletteTitleOverMetadataFrozen202();
    return 0;
}
if (only == "native-palette-affinity-frozen-rank")
{
    ChatControlChecks.NativePaletteAffinityFrozenRank();
    return 0;
}
if (only == "native-palette-open-history")
{
    ChatControlChecks.NativePaletteOpenHistory();
    return 0;
}
if (only == "native-palette-thread-picks")
{
    ChatControlChecks.NativePaletteRemembersThreadPicks();
    return 0;
}
if (only == "native-composer-italic-typing")
{
    ChatControlChecks.NativeComposerItalicTyping();
    return 0;
}
if (only == "native-composer-ordered-join")
{
    ChatControlChecks.NativeComposerOrderedJoin();
    return 0;
}
if (only == "native-composer-list-exit")
{
    ChatControlChecks.NativeComposerListExit();
    return 0;
}
if (only == "native-composer-deep-ordered-newline")
{
    ChatControlChecks.NativeComposerDeepOrderedNewline();
    return 0;
}
if (only == "native-composer-ordered-newline")
{
    ChatControlChecks.NativeComposerOrderedNewline();
    Console.WriteLine("Native ordered composer newline regression completed.");
    return 0;
}
if (only == "native-composer-bullet-newline")
{
    ChatControlChecks.NativeComposerBulletNewline();
    Console.WriteLine("Native bullet composer newline regression completed.");
    return 0;
}
if (only == "native-composer-code-tab")
{
    ChatControlChecks.NativeComposerCodeTab();
    return 0;
}
if (only == "native-composer-bullet-roundtrip")
{
    ChatControlChecks.NativeComposerListRoundtrip(ordered: false);
    return 0;
}
if (only == "native-composer-ordered-roundtrip")
{
    ChatControlChecks.NativeComposerListRoundtrip(ordered: true);
    return 0;
}
if (only == "native-composer-ordered-tab")
{
    ChatControlChecks.NativeComposerOrderedTab();
    return 0;
}
if (only == "native-composer-selection-marks")
{
    ChatControlChecks.NativeComposerSelectionMarks();
    return 0;
}
if (only == "native-composer-inline-emphasis")
{
    ChatControlChecks.NativeComposerInlineEmphasis();
    return 0;
}
if (only == "native-composer-code-indentation")
{
    ChatControlChecks.NativeComposerCodeIndentation();
    return 0;
}
if (only == "native-palette-pr-files438")
{
    ChatControlChecks.NativePalettePrFiles438();
    return 0;
}
if (only == "native-palette-pull-request")
{
    ChatControlChecks.NativePalettePullRequest();
    return 0;
}

if (only == "native-branch-pr-dismissal")
{
    ChatControlChecks.NativeBranchPrDismissal();
    return 0;
}
if (only == "native-details-linked-pr-status")
{
    ChatControlChecks.NativeDetailsLinkedPrStatus();
    return 0;
}
if (only == "native-current-branch-pr-visibility")
{
    ChatControlChecks.NativeCurrentBranchPrVisibility();
    return 0;
}
if (only == "native-palette-linked-pr-status")
{
    ChatControlChecks.NativePaletteLinkedPrStatus();
    return 0;
}
if (only == "native-palette-thread-metadata")
{
    ChatControlChecks.PaletteThreadMetadata();
    return 0;
}
if (only == "native-workflow-save-shortcut")
{
    ChatControlChecks.NativeWorkflowSaveShortcut();
    return 0;
}
if (only == "native-rendered-markdown-select-all")
{
    ChatControlChecks.NativeRenderedMarkdownSelectAll();
    return 0;
}
if (only == "native-recall-without-context")
{
    ChatControlChecks.NativeRecallWithoutContext();
    return 0;
}
if (only == "native-composer-history-edited-frozen-72")
{
    ChatControlChecks.NativeComposerHistoryEditedFrozen72();
    return 0;
}
if (only == "native-composer-history-skips-scheduled")
{
    ChatControlChecks.NativeComposerHistorySkipsScheduled();
    return 0;
}
if (only == "native-workflow-conflict")
{
    ChatControlChecks.NativeWorkflowConflict();
    return 0;
}
if (only == "native-palette-composition")
{
    ChatControlChecks.T3NativePaletteComposition();
    return 0;
}
if (only == "native-chat-canvas-layout")
{
    ChatControlChecks.T3NativeChatCanvasLayout();
    ChatControlChecks.T3NativeChatCanvasRepeatedMeasure();
    return 0;
}
if (only == "native-review-tiers")
{
    ChatControlChecks.NativeReviewTiers();
    return 0;
}
if (only == "native-review-group")
{
    ChatControlChecks.NativeReviewGroup();
    return 0;
}
if (only == "native-diff-order")
{
    ChatControlChecks.T3NativeDiffOrder();
    ChatControlChecks.T3NativeImageDraftRetention();
    ChatControlChecks.T3WorkspaceEntryLabelFilter();
    return 0;
}
if (only == "native-acp-duplicate-single-choice")
{
    ChatControlChecks.NativeAcpDuplicateSingleChoice();
    return 0;
}
if (only == "native-acp-duplicate-choice-labels")
{
    ChatControlChecks.NativeAcpDuplicateChoiceLabels();
    return 0;
}
if (only == "native-acp-optional-text")
{
    ChatControlChecks.NativeAcpOptionalText();
    return 0;
}
if (only == "native-acp-optional-choices")
{
    ChatControlChecks.NativeAcpOptionalChoices();
    return 0;
}
if (only == "native-acp-array-minimum")
{
    ChatControlChecks.NativeAcpArrayMinimum();
    return 0;
}
if (only == "native-acp-numeric-fields")
{
    ChatControlChecks.NativeAcpNumericFields();
    return 0;
}
if (only == "native-stopped-question-draft-text")
{
    ChatControlChecks.NativeStoppedQuestionDraftText();
    return 0;
}
if (only == "native-question-answer-recovery")
{
    ChatControlChecks.NativeQuestionAnswerRecovery();
    return 0;
}
if (only == "native-pending-question-navigation")
{
    ChatControlChecks.T3NativePendingQuestionNavigation();
    return 0;
}
if (only == "native-draft-review-cancel")
{
    ChatControlChecks.T3NativeDraftReviewCancelBoundary();
    return 0;
}
if (only == "native-sidebar-committed-copy-path")
{
    ChatControlChecks.NativeSidebarCommittedCopyPath();
    return 0;
}
if (only == "native-sidebar-demo-metadata")
{
    ChatControlChecks.NativeSidebarDemoMetadata();
    return 0;
}
if (only == "native-thread-pr-indicator")
{
    ChatControlChecks.T3ThreadPullRequestIndicator();
    return 0;
}
if (only == "native-late-project-model-seed")
{
    ChatControlChecks.NativeLateProjectModelSeed();
    return 0;
}
if (only == "native-hidden-project-model")
{
    ChatControlChecks.NativeHiddenProjectModel();
    return 0;
}
if (only == "native-catalog-selection-boundary")
{
    ChatControlChecks.T3NativeCatalogSelectionBoundary();
    return 0;
}
if (only == "native-composer-plan-mode-label")
{
    ChatControlChecks.NativeComposerPlanModeLabel();
    return 0;
}
if (only == "native-composer-ordered-prose-paste")
{
    ChatControlChecks.NativeComposerOrderedProsePaste();
    return 0;
}
if (only == "native-composer-list-literal")
{
    ChatControlChecks.T3NativeComposerListLiteral();
    Console.WriteLine("Native existing composer literal list paste regression completed.");
    return 0;
}
if (only == "native-historical-agent-completion")
{
    ChatControlChecks.NativeHistoricalAgentCompletion();
    return 0;
}
if (only == "native-agent-active-first-order")
{
    ChatControlChecks.NativeAgentActiveFirstOrder();
    return 0;
}
if (only == "native-subagent-history")
{
    ChatControlChecks.T3SubagentHistoryPresentation();
    return 0;
}
if (only == "native-update-competing-download")
{
    ChatControlChecks.T3UpdateRetryPresentation(competingDownload: true);
    return 0;
}
if (only == "native-update-cancel-late-failure")
{
    ChatControlChecks.T3UpdateRetryPresentation(cancelBeforeReady: true, cancelledTransportFails: true);
    return 0;
}
if (only == "native-update-http-failure")
{
    ChatControlChecks.T3UpdateRetryPresentation(httpFailure: true);
    return 0;
}
if (only == "native-update-cancel-before-ready")
{
    ChatControlChecks.T3UpdateRetryPresentation(cancelBeforeReady: true);
    return 0;
}
if (only == "native-update-retry-presentation")
{
    ChatControlChecks.T3UpdateRetryPresentation();
    return 0;
}
if (only == "native-launcher-typing")
{
    ChatControlChecks.NativeLauncherTyping();
    return 0;
}
if (only == "native-inspector-surface-keys")
{
    ChatControlChecks.NativeInspectorSurfaceKeys();
    return 0;
}
if (only == "native-inspector-tab-paging")
{
    ChatControlChecks.NativeInspectorTabPaging();
    return 0;
}
if (only == "native-inspector-add-keys")
{
    ChatControlChecks.NativeInspectorAddKeys();
    return 0;
}
if (only == "native-closed-side-shortcut-denial")
{
    ChatControlChecks.NativeClosedSideChat(checkShortcutDenial: true);
    return 0;
}
if (only == "native-closed-side-chat")
{
    ChatControlChecks.NativeClosedSideChat();
    return 0;
}
if (only == "native-project-import-grouping-boundaries")
{
    ChatControlChecks.NativeProjectImportGroupingBoundaries();
    return 0;
}
if (only == "native-owned-file-tab-reopen")
{
    ChatControlChecks.NativeOwnedFileTabReopen();
    return 0;
}
if (only == "native-closed-panel-history")
{
    ChatControlChecks.NativePanelHistory();
    return 0;
}
if (only == "native-closed-panel-shortcut-queue")
{
    ChatControlChecks.NativeClosedPanelShortcutQueue();
    return 0;
}
if (only == "native-inspector-bulk-close-history")
{
    ChatControlChecks.NativeInspectorBulkCloseHistory();
    return 0;
}
if (only == "native-inspector-explicit-reopen")
{
    ChatControlChecks.T3NativeInspectorExplicitReopen();
    return 0;
}
if (only == "native-thread-toolbar-navigation")
{
    ChatControlChecks.T3NativeThreadToolbarNavigation();
    return 0;
}
if (only == "native-palette-contrast")
{
    ChatControlChecks.T3BuiltInPaletteContrast();
    ChatControlChecks.T3NativeExpandedImage();
    ChatControlChecks.T3NativeAttachmentImagePlaceholder();
    ChatControlChecks.T3NativeLiteralContextUndo();
    ChatControlChecks.T3AttachmentPreviewSizing();
    return 0;
}
if (only == "native-expanded-image")
{
    ChatControlChecks.T3NativeExpandedImage();
    return 0;
}
if (only == "native-codex-artifact-template-draft")
{
    ChatControlChecks.NativeCodexArtifactTemplateDraft();
    return 0;
}
if (only == "native-draft-ink-curve-physical")
{
    ChatControlChecks.NativeDraftInkCurvePhysical();
    return 0;
}
if (only == "native-draft-image-undo")
{
    ChatControlChecks.NativeDraftImageUndo();
    return 0;
}
if (only == "native-draft-image-text")
{
    ChatControlChecks.NativeDraftImageText();
    return 0;
}
if (only == "native-draft-image-text-overlap")
{
    ChatControlChecks.NativeDraftImageText(eraseMixed: false);
    ChatControlChecks.NativeDraftImageText(eraseMixed: true);
    return 0;
}
if (only == "native-draft-image-gallery")
{
    ChatControlChecks.NativeDraftImageGallery();
    return 0;
}
if (only == "native-draft-image-gallery-scope")
{
    ChatControlChecks.NativeDraftImageGalleryScope();
    return 0;
}
if (only == "native-draft-image-ink")
{
    ChatControlChecks.NativeDraftImageInk();
    return 0;
}
if (only == "native-draft-ink-curve")
{
    ChatControlChecks.NativeDraftInkCurve();
    return 0;
}
if (only == "native-viewed-images")
{
    ChatControlChecks.NativeViewedImages();
    return 0;
}
if (only == "native-viewed-image-gallery")
{
    ChatControlChecks.NativeViewedImages(openGallery: true);
    return 0;
}
if (only == "native-attachment-image-placeholder")
{
    ChatControlChecks.T3NativeAttachmentImagePlaceholder();
    return 0;
}
if (only == "native-literal-context-undo")
{
    ChatControlChecks.T3NativeLiteralContextUndo();
    return 0;
}
if (only == "native-attachment-preview-sizing")
{
    ChatControlChecks.T3AttachmentPreviewSizing();
    return 0;
}
if (only == "native-typography")
{
    ChatControlChecks.NativeTypography();
    return 0;
}
if (only == "native-thread-navigation-shortcuts")
{
    ChatControlChecks.NativeThreadNavigationShortcuts();
    return 0;
}
if (only == "native-project-disabled-model-picker-frozen-321")
{
    ChatControlChecks.NativeProjectDisabledModelPickerFrozen321();
    return 0;
}
if (only == "native-opencode-search-sources")
{
    ChatControlChecks.NativeOpenCodeSearchSources();
    return 0;
}
if (only == "native-model-score-frozen-6")
{
    ChatControlChecks.NativeModelScoreFrozen6();
    return 0;
}
if (only == "native-pr-composer-drag")
{
    ChatControlChecks.NativePullRequestComposerDrag();
    return 0;
}
if (only == "native-thread-visit-shortcut")
{
    ChatControlChecks.NativeThreadVisitShortcut();
    return 0;
}
if (only == "native-titlebar-thread-history")
{
    ChatControlChecks.NativeTitlebarThreadHistory();
    return 0;
}
if (only == "native-composer-usage-shortcut")
{
    ChatControlChecks.NativeComposerUsageShortcut();
    return 0;
}
if (only == "native-interface-font-choices")
{
    ChatControlChecks.NativeInterfaceFontChoices();
    return 0;
}
if (only == "native-interface-font")
{
    ChatControlChecks.NativeInterfaceFont();
    return 0;
}
if (only == "native-sidebar-navigation-preferences")
{
    ChatControlChecks.NativeSidebarNavigationPreferences();
    return 0;
}
if (only == "native-usage-shortcut-settings")
{
    ChatControlChecks.NativeUsageShortcutSettings();
    return 0;
}
if (only == "native-t3-theme-canvas-strict")
{
    ChatControlChecks.NativeT3ThemeCanvasStrict();
    return 0;
}
if (only is "native-vscode-literal-theme-roles-paste" or "native-vscode-literal-theme-roles-file")
{
    ChatControlChecks.NativeVsCodeLiteralThemeRoles(only == "native-vscode-literal-theme-roles-file");
    return 0;
}
if (only == "native-editor-theme-canvas-fallback")
{
    ChatControlChecks.NativeEditorThemeCanvasFallback();
    return 0;
}
if (only == "native-imported-theme-removal-canonical")
{
    ChatControlChecks.NativeImportedThemeRemovalCanonical();
    return 0;
}
if (only == "native-imported-theme-removal-raw")
{
    ChatControlChecks.NativeImportedThemeRemovalRaw();
    return 0;
}
if (only == "native-theme-file-variant")
{
    ChatControlChecks.NativeThemeFileVariant();
    return 0;
}
if (only == "native-theme-canonical-name-vectors")
{
    ChatControlChecks.NativeThemeCanonicalNameVectors();
    return 0;
}
if (only == "native-imported-theme-edit")
{
    ChatControlChecks.NativeImportedThemeEdit();
    return 0;
}
if (only is "native-editor-theme-import-paste" or "native-editor-theme-import-file")
{
    ChatControlChecks.NativeEditorThemeImport(only == "native-editor-theme-import-file");
    return 0;
}
if (only == "native-theme-boot-choice")
{
    ChatControlChecks.T3NativeThemeBootChoice();
    return 0;
}
if (only == "native-attachment-send-edits")
{
    ChatControlChecks.NativeAttachmentSendEdits();
    return 0;
}
if (only == "native-composer-folder-drop-boundaries")
{
    ChatControlChecks.NativeComposerFolderDropBoundaries();
    return 0;
}
if (only == "native-composer-folder-drop")
{
    ChatControlChecks.NativeComposerFolderDrop();
    return 0;
}
if (only == "native-attachment-oversize-local-path")
{
    ChatControlChecks.NativeOversizedAttachmentLocalPath();
    return 0;
}
if (only == "native-attachment-oversize-clipboard")
{
    ChatControlChecks.NativeOversizedAttachmentLocalPath(pasteFromClipboard: true);
    ChatControlChecks.NativeOversizedAttachmentLocalPath("approval", pasteFromClipboard: true);
    return 0;
}
if (only == "native-attachment-oversize-path-failure-oracles")
{
    ChatControlChecks.NativeOversizedAttachmentLocalPath("failure-oracles");
    return 0;
}
if (only == "native-attachment-oversize-path-denials")
{
    ChatControlChecks.NativeOversizedAttachmentLocalPath("launcher");
    ChatControlChecks.NativeOversizedAttachmentLocalPath("server");
    ChatControlChecks.NativeOversizedAttachmentLocalPath("symlink");
    return 0;
}
if (only == "native-composer-named-link-paste")
{
    await ChatControlChecks.NativeComposerNamedLinkPaste();
    return 0;
}
if (only == "native-composer-pdf-paste")
{
    ChatControlChecks.NativeComposerPdfPaste();
    return 0;
}
if (only == "native-attachment-combined-quota")
{
    ChatControlChecks.NativeAttachmentQuota();
    Console.WriteLine("Existing native combined attachment quota regression completed.");
    return 0;
}
if (only == "native-selected-oversize-png")
{
    ChatControlChecks.NativeSelectedOversizePng();
    return 0;
}
if (only == "composer-attachment-import")
{
    ChatControlChecks.ComposerAttachmentImport();
    return 0;
}
if (only == "native-image-draft-retention")
{
    ChatControlChecks.T3NativeImageDraftRetention();
    return 0;
}
if (only == "native-workspace-entry-label-filter")
{
    ChatControlChecks.T3WorkspaceEntryLabelFilter();
    return 0;
}
if (only == "native-composer-block-literal")
{
    ChatControlChecks.T3NativeComposerBlockShortcutsLiteral();
    return 0;
}
if (only == "native-confirmation-cancel")
{
    ChatControlChecks.T3ConfirmationCancellationBoundary();
    return 0;
}
if (only == "native-codex-fast-steer")
{
    ChatControlChecks.NativeCodexFastSteer();
    return 0;
}
if (only == "native-codex-manual-resume-busy")
{
    ChatControlChecks.NativeCodexManualResume(writerBusy: true);
    return 0;
}
if (only == "native-empty-enter-resume")
{
    ChatControlChecks.NativeCodexResumeAfterConfirmedStop(viaEnter: true);
    return 0;
}
if (only == "native-resume-visit-cancel")
{
    ChatControlChecks.NativeCodexResumeAfterConfirmedStop(switchDuringPreparation: true);
    return 0;
}
if (only == "native-codex-resume-after-confirmed-stop")
{
    ChatControlChecks.NativeCodexResumeAfterConfirmedStop();
    return 0;
}
if (only == "native-linux-terminal-canonical-long-input")
{
    ChatControlChecks.NativeLinuxTerminalCanonicalLongInput();
    return 0;
}
if (only == "native-claude-title-sync")
{
    ChatControlChecks.NativeClaudeTitleSync();
    return 0;
}
if (only == "native-claude-checklist-replacement")
{
    ChatControlChecks.NativeClaudeChecklistReplacement();
    return 0;
}
if (only == "native-approval-visible-controls")
{
    ChatControlChecks.NativeApprovalVisibleControls();
    return 0;
}
if (only == "native-codex-file-approval-order")
{
    ChatControlChecks.NativeCodexFileApprovalOrder();
    return 0;
}
if (only == "native-codex-restart-resume-frozen-275")
{
    ChatControlChecks.NativeCodexRestartResumeFrozen275();
    return 0;
}
if (only == "native-archived-composer-queue-claim")
{
    ChatControlChecks.NativeArchivedComposerQueueClaim();
    return 0;
}
if (only == "native-codex-durable-starting")
{
    ChatControlChecks.NativeCodexDurableStarting();
    return 0;
}
if (only == "native-composer-capture-shortcut")
{
    ChatControlChecks.NativeComposerCaptureShortcut();
    return 0;
}
if (only == "native-composer-dictation-caret")
{
    ChatControlChecks.NativeComposerDictationCaret();
    return 0;
}
if (only == "native-composer-dictation-hold-startup")
{
    ChatControlChecks.NativeComposerDictationHoldStartup();
    return 0;
}
if (only == "native-composer-dictation-escape")
{
    ChatControlChecks.NativeComposerDictationEscape();
    return 0;
}
if (only == "native-composer-dictation-insertion")
{
    ChatControlChecks.NativeComposerDictationInsertion();
    return 0;
}
if (only == "native-linux-microphone-picker")
{
    ChatControlChecks.NativeLinuxMicrophonePicker();
    return 0;
}
if (only == "native-voice-dictionary-punctuation")
{
    ChatControlChecks.NativeVoiceDictionaryPunctuation();
    return 0;
}
if (only == "native-composer-dictation-retry")
{
    ChatControlChecks.NativeComposerDictationRetry();
    return 0;
}
if (only == "native-scheduled-prompt-card")
{
    ChatControlChecks.NativeScheduledPromptCard();
    return 0;
}
if (only == "native-acp-running-command-output")
{
    ChatControlChecks.NativeAcpRunningCommandOutput();
    return 0;
}
if (only == "native-acp-preview-owned-terminal-output")
{
    ChatControlChecks.NativeAcpPreviewOwnedTerminalOutput();
    return 0;
}
if (only == "native-provider-oversized-request")
{
    ChatControlChecks.NativeProviderOversizedRequest();
    return 0;
}
if (only == "native-acp-manual-busy-retry")
{
    ChatControlChecks.NativeAcpManualBusyRetry();
    return 0;
}
if (only == "native-acp-compact-exact-target")
{
    ChatControlChecks.NativeAcpCompactTarget();
    return 0;
}
if (only == "native-codex-manual-resume")
{
    ChatControlChecks.NativeCodexManualResume();
    return 0;
}
if (only == "native-claude-imported-resume-refusal")
{
    ChatControlChecks.ClaudeImportedResumeRefusal();
    return 0;
}
if (only == "native-composer-inline-feedback")
{
    ChatControlChecks.T3ComposerInlineFeedbackBoundary();
    return 0;
}
if (only == "native-office-date-display")
{
    ChatControlChecks.T3NativeOfficeDateDisplay();
    return 0;
}
if (only == "native-passive-file-panel")
{
    ChatControlChecks.T3NativePassiveFilePanel();
    return 0;
}
if (only == "native-inert-queue-skill")
{
    ChatControlChecks.T3InertQueueSkillPreview();
    return 0;
}
if (only == "native-pr-markdown-lines")
{
    ChatControlChecks.T3NativePullRequestMarkdownLineBreaks();
    return 0;
}
if (only == "native-settings-search-composition")
{
    ChatControlChecks.T3SettingsSearchComposition();
    return 0;
}
if (only == "native-thread-pr-row-status")
{
    ChatControlChecks.T3NativeThreadDetailsPrRowStatus();
    return 0;
}
if (only == "native-remote-workspace-editors")
{
    ChatControlChecks.NativeRemoteWorkspaceEditors();
    return 0;
}
if (only == "native-editor-picker-labels")
{
    ChatControlChecks.T3EditorPickerLabels();
    return 0;
}
if (only == "native-sidebar-remount")
{
    ChatControlChecks.T3NativeSidebarRemount();
    return 0;
}
if (only == "native-dismiss-turn-failure-notice")
{
    ChatControlChecks.NativeDismissTurnFailureNotice(args.Contains("--dark", StringComparer.Ordinal));
    return 0;
}
if (only == "native-turn-error-notices")
{
    ChatControlChecks.T3FailedTurnNoticeText();
    return 0;
}
if (only == "composer-page-boundary")
{
    ChatControlChecks.ComposerPageBoundary();
    return 0;
}
if (only == "native-citation-response-focus")
{
    ChatControlChecks.NativeCitationResponseFocus();
    return 0;
}
if (only == "native-live-work-group-follow")
{
    ChatControlChecks.NativeLiveWorkGroupFollow();
    return 0;
}
if (only == "native-timeline-follow-rearm")
{
    ChatControlChecks.T3NativeTimelineFollowRearm();
    return 0;
}
if (only == "native-timeline-viewport-input")
{
    ChatControlChecks.T3NativeTimelineViewportInput();
    return 0;
}
if (only == "native-code-highlight-cache")
{
    await ChatControlChecks.NativeCodeHighlightCache();
    return 0;
}
if (only == "native-markdown-stream-blocks")
{
    ChatControlChecks.T3NativeMarkdownStreamBlocks();
    return 0;
}
if (only == "native-turn-detail-caption")
{
    ChatControlChecks.T3NativeTurnDetailCaption();
    return 0;
}
if (only == "native-composer-action-visibility")
{
    ChatControlChecks.T3NativeComposerActionVisibility();
    return 0;
}
if (only == "native-passive-release-notes-regression")
{
    ChatControlChecks.NativePassiveReleaseNotesRegression();
    return 0;
}
if (only == "native-raw-github-release-notes")
{
    ChatControlChecks.NativeRawGitHubReleaseNotes();
    return 0;
}
if (only == "native-opencode-edit-deletion-frozen-48")
{
    ChatControlChecks.NativeOpenCodeEditDeletionFrozen48();
    return 0;
}
if (only == "native-opencode-empty-companion-frozen-167")
{
    ChatControlChecks.NativeOpenCodeSimpleAddPatch(emptyCompanion: true);
    return 0;
}
if (only == "native-opencode-simple-add-patch")
{
    ChatControlChecks.NativeOpenCodeSimpleAddPatch();
    return 0;
}
if (only == "native-opencode-whole-read-boundary")
{
    ChatControlChecks.NativeOpenCodeWholeReadBoundary();
    return 0;
}
if (only == "native-opencode-whole-read-excerpt")
{
    ChatControlChecks.NativeOpenCodeWholeReadExcerpt();
    return 0;
}
if (only == "native-opencode-literal-tsv-read")
{
    ChatControlChecks.NativeOpenCodeLiteralTsvRead();
    return 0;
}
if (only == "native-opencode-headerless-read-excerpt")
{
    ChatControlChecks.NativeOpenCodeHeaderlessReadExcerpt();
    return 0;
}
if (only == "native-opencode-read-excerpt")
{
    ChatControlChecks.NativeOpenCodeReadExcerpt();
    return 0;
}
if (only == "native-grep-display-highlights")
{
    ChatControlChecks.NativeGrepDisplayHighlights();
    return 0;
}
if (only == "native-file-match-display")
{
    ChatControlChecks.T3FileMatchDisplay();
    return 0;
}
if (only == "native-thread-sender-disclosure")
{
    ChatControlChecks.NativeThreadSenderDisclosure();
    return 0;
}
if (only == "native-find-crlf-highlights")
{
    ChatControlChecks.NativeFindCrlfHighlights();
    return 0;
}
if (only == "native-scroll-latest-remount")
{
    ChatControlChecks.NativeScrollLatestRemount();
    return 0;
}
if (only == "native-find-switch-remembered-row")
{
    ChatControlChecks.NativeFindSwitchRememberedRow();
    return 0;
}
if (only == "native-find-reopen-visible-occurrence")
{
    ChatControlChecks.NativeFindReopenVisibleOccurrence();
    return 0;
}
if (only == "native-find-visible-ranges")
{
    ChatControlChecks.T3NativeFindVisibleRanges();
    return 0;
}
if (only == "native-side-pane-destination")
{
    ChatControlChecks.T3NativeSidePaneDestination();
    return 0;
}
if (only == "native-peer-completion-unread")
{
    ChatControlChecks.NativePeerCompletionUnread();
    return 0;
}
if (only == "native-background-visit")
{
    ChatControlChecks.NativeBackgroundVisit();
    return 0;
}
if (only == "native-attention-stretch-vectors")
{
    ChatControlChecks.NativeAttentionStretchVectors();
    return 0;
}
if (only == "native-attention-stretch")
{
    ChatControlChecks.NativeDelegatedRequestAnnouncement(attentionStretch: true);
    return 0;
}
if (only == "native-delegated-request-announcement")
{
    ChatControlChecks.NativeDelegatedRequestAnnouncement();
    return 0;
}
if (only == "native-background-snoozed-attention")
{
    ChatControlChecks.NativeBackgroundSnoozedAttention();
    return 0;
}
if (only == "native-focus-settled-announcements")
{
    ChatControlChecks.NativeFocusSettledAnnouncements();
    return 0;
}
if (only == "native-background-completion-order")
{
    ChatControlChecks.NativeBackgroundThreadAnnouncement(replayOlder: true);
    return 0;
}
if (only == "native-background-thread-announcement")
{
    ChatControlChecks.NativeBackgroundThreadAnnouncement();
    return 0;
}
if (only == "native-visit-projection")
{
    ChatControlChecks.T3NativeVisitProjection();
    return 0;
}
if (only == "composer-slash")
{
    ChatControlChecks.ComposerSlashMenu();
    return 0;
}
if (only == "native-composer-project-mentions")
{
    ChatControlChecks.NativeComposerProjectMentions();
    return 0;
}
if (only == "native-composer-model-mentions")
{
    ChatControlChecks.NativeComposerModelMentions();
    return 0;
}
if (only == "native-composer-path-search")
{
    ChatControlChecks.NativeComposerPathSearch();
    return 0;
}
if (only == "native-composer-revoked-path")
{
    ChatControlChecks.NativeComposerRevokedPath();
    return 0;
}
if (only == "native-composer-trigger-dismissal")
{
    ChatControlChecks.NativeComposerTriggerDismissal();
    return 0;
}
if (only == "composer-menu-keys")
{
    ChatControlChecks.T3NativeComposerMenuKeyOwnership();
    return 0;
}
if (only == "timeline-streaming-restore")
{
    ChatControlChecks.T3NativeStreamingRestoreHandoff();
    return 0;
}
if (only == "native-model-pick-persistence")
{
    ChatControlChecks.T3NativeModelPickPersistence();
    return 0;
}
if (only == "native-question-digit-focus")
{
    ChatControlChecks.T3QuestionDigitFocus();
    return 0;
}
if (only == "native-details-summary-only")
{
    ChatControlChecks.NativeDetailsSummaryOnly();
    return 0;
}
if (only == "native-details-coalesced-refresh")
{
    ChatControlChecks.NativeDetailsCoalescedRefresh();
    return 0;
}
if (only == "native-thread-details-refresh-ownership")
{
    ChatControlChecks.T3NativeThreadDetailsRefreshOwnership();
    return 0;
}
if (only == "native-workspace-focus-cycle")
{
    ChatControlChecks.NativeWorkspaceFocusCycle();
    return 0;
}
if (only == "native-inspector-collapse-composer-focus")
{
    ChatControlChecks.NativeInspectorCollapseComposerFocus();
    return 0;
}
if (only == "native-inspector-last-tab-focus42")
{
    ChatControlChecks.NativeInspectorLastTabFocus42();
    return 0;
}
if (only == "native-inspector-last-tab-focus42-guards")
{
    ChatControlChecks.NativeInspectorLastTabFocus42Guards();
    return 0;
}
if (only is "native-workspace-focus-panel-removed" or "native-workspace-focus-timeline-removed" or "native-workspace-focus-timeline-disabled" or "native-workspace-focus-new-owner")
{
    ChatControlChecks.NativeWorkspaceRemovedActionFocus(only);
    return 0;
}
if (only == "native-details-focus-recovery")
{
    ChatControlChecks.NativeDetailsFocusRecovery();
    return 0;
}
if (only == "native-thread-details-reopen")
{
    ChatControlChecks.T3NativeThreadDetailsReopen();
    return 0;
}
if (only == "native-queued-edited-attachment-stash")
{
    ChatControlChecks.NativeQueuedAttachmentRemoval(stashEdited: true);
    return 0;
}
if (only is null or "native-queued-attachment-removal")
{
    ChatControlChecks.NativeQueuedAttachmentRemoval();
    if (only is not null) return 0;
}
if (only == "native-queued-edit-regressions")
{
    ChatControlChecks.T3NativeQueuedComposerEdit();
    return 0;
}
if (only == "native-add-project-path-edit-revision")
{
    ChatControlChecks.NativeDraftAddProjectFolderBridge(args.Contains("--dark", StringComparer.Ordinal), changedPath: true);
    return 0;
}
if (only == "native-late-add-project-focus")
{
    ChatControlChecks.NativeDraftAddProjectFolderBridge(args.Contains("--dark", StringComparer.Ordinal), lateCompletion: true);
    return 0;
}
if (only == "native-draft-add-project-folder-bridge")
{
    ChatControlChecks.NativeDraftAddProjectFolderBridge(args.Contains("--dark", StringComparer.Ordinal));
    return 0;
}

if (only == "native-files-search-markdown-rtl-bridge")
{
    ChatControlChecks.NativeFilesSearchMarkdownRtlBridge(args.Contains("--dark", StringComparer.Ordinal));
    return 0;
}

if (only == "native-home-root-filename-search")
{
    ChatControlChecks.NativeHomeRootFilenameSearch();
    return 0;
}
if (only == "native-file-name-recursive-basename")
{
    ChatControlChecks.NativeFileNameRecursiveBasename();
    return 0;
}
if (only == "native-file-name-relative-exclusion")
{
    ChatControlChecks.NativeFileNameRelativeExclusion();
    return 0;
}
if (only == "native-file-name-negative-extensions")
{
    ChatControlChecks.NativeFileNameNegativeExtensions();
    return 0;
}
if (only == "native-file-name-search-filters")
{
    ChatControlChecks.NativeFileNameSearchFilters();
    Console.WriteLine("native filename positive filters and scoped directory prefix accepted.");
    return 0;
}
if (only == "native-file-name-search-debounce")
{
    ChatControlChecks.NativeFileNameSearchDebounce(args.Contains("--dark", StringComparer.Ordinal));
    return 0;
}

if (only == "native-file-name-search-pending-navigation")
{
    ChatControlChecks.NativeFileNameSearchPendingNavigation();
    return 0;
}
if (only == "native-queued-edit-metadata")
{
    ChatControlChecks.T3NativeQueuedEditMetadataBoundary();
    return 0;
}
if (only == "native-model-pick-retry")
{
    ChatControlChecks.T3NativeModelPickRetry();
    return 0;
}
if (only == "native-turn-status-and-detail")
{
    ChatControlChecks.T3NativeTurnStatusAndDetail();
    return 0;
}
if (only == "native-deferred-draft-owner")
{
    ChatControlChecks.T3NativeDeferredDraftOwner();
    return 0;
}
if (only == "native-pr-explicit-author-query")
{
    ChatControlChecks.NativePrExplicitAuthorQuery();
    return 0;
}
if (only == "native-pr-label-query")
{
    ChatControlChecks.NativePrLabelQuery();
    return 0;
}
if (only == "native-pr-quoted-number")
{
    ChatControlChecks.NativePrQuotedNumber();
    return 0;
}
if (only == "native-pr-query-ranking")
{
    ChatControlChecks.NativePrQueryRanking();
    return 0;
}
if (only == "native-sidebar-pull-requests-focus")
{
    ChatControlChecks.NativeSidebarPullRequestsFocus();
    return 0;
}
if (only == "native-pr-detail-reopen")
{
    ChatControlChecks.NativePrDetailReopen();
    return 0;
}
if (only == "native-pr-local-partial-word133")
{
    ChatControlChecks.NativePrLocalPartialWord133();
    return 0;
}
if (only == "native-pr-list-query")
{
    ChatControlChecks.NativePrListQuery();
    return 0;
}
if (only == "native-changes-automatic-base")
{
    ChatControlChecks.NativeChangesAutomaticBase();
    return 0;
}
if (only == "native-provider-setup-list-cta")
{
    ChatControlChecks.NativeProviderSetupListCta();
    return 0;
}
if (only == "native-provider-status-dismissal")
{
    ChatControlChecks.NativeProviderStatusDismissal();
    return 0;
}
if (only == "native-pr-saved-view-update")
{
    ChatControlChecks.NativePrSavedViewUpdate();
    return 0;
}
if (only == "native-pr-saved-view-management")
{
    ChatControlChecks.NativePrSavedViewManagement();
    return 0;
}
if (only == "native-pr-saved-view")
{
    ChatControlChecks.NativePrSavedView();
    return 0;
}
if (only == "native-inline-recommended-prompt")
{
    ChatControlChecks.NativeInlineRecommendedPrompt();
    return 0;
}
if (only == "native-thread-details-grip-reorder")
{
    ChatControlChecks.NativeThreadDetailsGripReorder();
    return 0;
}
if (only == "native-thread-details-grip-guards")
{
    ChatControlChecks.NativeThreadDetailsGripGuards();
    return 0;
}
if (only == "native-thread-context-observation")
{
    ChatControlChecks.NativeThreadContextObservation();
    return 0;
}
if (only == "native-thread-details-recorded-snapshot")
{
    ChatControlChecks.NativeThreadDetailsRecordedSnapshot();
    return 0;
}
if (only == "native-authored-context-label")
{
    await ChatControlChecks.NativeAuthoredContextLabel();
    return 0;
}
if (only == "native-authored-context-projection")
{
    ChatControlChecks.NativeAuthoredContextProjection();
    return 0;
}
if (only == "native-chat-literal-data-png")
{
    await ChatControlChecks.NativeChatLiteralDataPng();
    return 0;
}
if (only == "native-authored-linked-sender-file")
{
    ChatControlChecks.NativeAuthoredLinkedSenderFileCode();
    return 0;
}
if (only == "native-authored-recorded-file-code")
{
    await ChatControlChecks.NativeAuthoredRecordedFileCode();
    return 0;
}
if (only == "native-authored-plain-web-link")
{
    await ChatControlChecks.NativeAuthoredPlainWebLink();
    return 0;
}
if (only == "native-authored-hardbreak539")
{
    await ChatControlChecks.NativeAuthoredHardBreak539();
    return 0;
}
if (only == "native-authored-hardbreak539-direct")
{
    ChatControlChecks.NativeAuthoredHardBreak539Direct();
    return 0;
}
if (only == "native-authored-hardbreak539-rebind")
{
    await ChatControlChecks.NativeAuthoredHardBreak539Rebind();
    return 0;
}
if (only == "native-authored-strike-copy")
{
    await ChatControlChecks.NativeAuthoredStrikeCopy();
    return 0;
}
if (only == "native-pr-checks-filter")
{
    ChatControlChecks.NativePrChecksFilter();
    return 0;
}
if (only == "native-pr-private-draft-guards")
{
    ChatControlChecks.NativePrPrivateDraftGuards();
    return 0;
}
if (only == "native-pr-private-draft-frozen-39")
{
    ChatControlChecks.NativePrPrivateDraftFrozen39();
    return 0;
}
if (only == "native-pr-issue-comment-draft")
{
    ChatControlChecks.NativePrIssueCommentDraft();
    return 0;
}
if (only == "native-pr-review-body-draft")
{
    ChatControlChecks.NativePrReviewBodyDraft();
    Console.WriteLine("Native PR review body draft existing regression accepted.");
    return 0;
}
if (only == "native-pr-live-draft-badge")
{
    ChatControlChecks.NativePrLiveDraftBadge();
    return 0;
}
if (only == "native-pr-copy-link")
{
    ChatControlChecks.NativePrCopyLink();
    return 0;
}
if (only == "native-pr-duplicate-workflow-check76")
{
    ChatControlChecks.NativePrDuplicateWorkflowCheck76();
    return 0;
}
if (only == "native-pr-review-before-commit40")
{
    ChatControlChecks.NativePrReviewBeforeCommit40();
    return 0;
}
if (only == "native-pr-individual-check-status")
{
    ChatControlChecks.NativePrIndividualCheckStatus();
    return 0;
}
if (only == "native-pr-check-failure-priority")
{
    ChatControlChecks.NativePrCheckFailurePriority();
    return 0;
}
if (only == "native-pr-summary-footnotes")
{
    ChatControlChecks.NativePrSummaryFootnotes();
    return 0;
}
if (only == "native-pr-web-reference")
{
    ChatControlChecks.NativePrWebReference();
    return 0;
}
if (only == "native-pr-web-reference-scope")
{
    ChatControlChecks.NativePrWebReferenceScope();
    return 0;
}
if (only == "native-pr-linked-thread-summaries")
{
    ChatControlChecks.NativePrLinkedThreadSummaries();
    return 0;
}
if (only == "native-pr-link-by-owned-number")
{
    ChatControlChecks.NativePrLinkByOwnedNumber();
    return 0;
}
if (only == "native-pr-canonical-unloaded-number")
{
    ChatControlChecks.NativePrCanonicalUnloadedNumber();
    return 0;
}
if (only == "native-pr-missing-anchor-foreground")
{
    ChatControlChecks.NativePrMissingAnchorForeground();
    return 0;
}
if (only == "native-pr-anchor-input-and-cancellation")
{
    ChatControlChecks.NativePrAnchorInputAndCancellation();
    return 0;
}
if (only == "native-pr-summary-literal-comments")
{
    ChatControlChecks.NativePrSummaryCommentExcerpts(args.Contains("--dark", StringComparer.Ordinal), literalComments: true);
    return 0;
}
if (only == "native-pr-summary-comment-excerpts")
{
    ChatControlChecks.NativePrSummaryCommentExcerpts(args.Contains("--dark", StringComparer.Ordinal));
    return 0;
}
if (only == "native-pull-request-markdown")
{
    ChatControlChecks.T3NativePullRequestMarkdown();
    return 0;
}
if (only == "native-timeline-tooltip-scroll")
{
    ChatControlChecks.NativeTimelineTooltipScroll();
    return 0;
}
if (only == "native-timeline-minimap-wheel")
{
    ChatControlChecks.T3NativeTimelineMinimapWheel();
    return 0;
}
if (only == "native-borrow-unowned-dirty-pr-worktree")
{
    ChatControlChecks.NativeBorrowUnownedDirtyPullRequestWorktree();
    return 0;
}
if (only == "native-existing-pr-worktree-stale-origin")
{
    ChatControlChecks.NativeExistingPrWorktreeStaleOrigin();
    return 0;
}
if (only == "native-open-existing-dirty-pr-worktree")
{
    ChatControlChecks.NativeOpenExistingDirtyPullRequestWorktree();
    return 0;
}
if (only == "native-open-local-pr-branch")
{
    ChatControlChecks.NativeOpenLocalPullRequestBranch();
    return 0;
}
if (only == "native-offline-pr-history")
{
    ChatControlChecks.T3OfflinePullRequestHistory();
    Console.WriteLine("native offline PR history regression completed: existing assertions returned");
    return 0;
}
if (only == "native-inspector-git-folders")
{
    ChatControlChecks.NativeInspectorGitFolders();
    return 0;
}
if (only == "native-workspace-absolute-path")
{
    ChatControlChecks.NativeWorkspaceAbsolutePath();
    return 0;
}
if (only == "native-workspace-text-create")
{
    ChatControlChecks.NativeWorkspaceTextCreation();
    return 0;
}
if (only == "native-local-issue-threads")
{
    ChatControlChecks.T3LocalIssueThreads();
    return 0;
}
if (only == "native-project-folder-promotion")
{
    ChatControlChecks.T3ProjectFolderPromotion();
    return 0;
}
if (only == "native-move-unsent-project-draft")
{
    ChatControlChecks.T3MoveUnsentProjectDraft();
    return 0;
}
if (only == "native-worktree-queue-hold")
{
    ChatControlChecks.NativeWorktreeQueueHold();
    return 0;
}
if (only == "native-local-side-chat")
{
    ChatControlChecks.T3LocalSideChat();
    return 0;
}
if (only == "native-snooze-sweep")
{
    ChatControlChecks.T3NativeSnoozeSweep();
    return 0;
}
if (only == "native-host-pressure")
{
    ChatControlChecks.HostPressureWarning();
    return 0;
}
if (only == "native-sidebar-named-tree-header-focus")
{
    ChatControlChecks.NativeSidebarNamedTreeHeaderFocus();
    return 0;
}
if (only == "native-sidebar-adjacent-heading-join")
{
    ChatControlChecks.NativeSidebarAdjacentHeadingJoin();
    return 0;
}
if (only == "native-sidebar-expanded-group-rank-preview")
{
    ChatControlChecks.NativeSidebarExpandedGroupRankPreview();
    return 0;
}
if (only == "native-sidebar-adjacent-ordinary-rank-drag")
{
    ChatControlChecks.NativeSidebarAdjacentOrdinaryRankDrag();
    return 0;
}
if (only == "native-sidebar-top-group-rank-drag")
{
    ChatControlChecks.NativeSidebarTopGroupRankDrag();
    return 0;
}
if (only == "native-sidebar-collapsed-group-rank-drag")
{
    ChatControlChecks.NativeSidebarCollapsedGroupRankDrag();
    return 0;
}
if (only == "native-sidebar-zero-release-56-guards")
{
    ChatControlChecks.NativeSidebarZeroRelease56Guards();
    return 0;
}
if (only == "native-sidebar-zero-release-56")
{
    ChatControlChecks.NativeSidebarZeroRelease56();
    return 0;
}
if (only == "native-sidebar-group-rank-drag")
{
    ChatControlChecks.NativeSidebarGroupRankDrag();
    return 0;
}
if (only == "native-sidebar-active-group-keys")
{
    ChatControlChecks.NativeSidebarActiveGroupKeys();
    return 0;
}
if (only == "native-sidebar-shelf-focus")
{
    ChatControlChecks.NativeSidebarShelfFocus();
    return 0;
}
if (only == "native-sidebar-window-return")
{
    ChatControlChecks.NativeSidebarWindowReturn();
    return 0;
}
if (only == "native-sidebar-tree-header-focus")
{
    ChatControlChecks.NativeSidebarTreeHeaderFocus();
    return 0;
}
if (only == "native-sidebar-row-focus")
{
    ChatControlChecks.NativeSidebarRowFocus();
    return 0;
}
if (only == "native-sidebar-refresh-focus")
{
    ChatControlChecks.T3NativeSidebarRefreshFocus();
    return 0;
}
if (only == "native-sidebar-multilingual-frozen-524")
{
    ChatControlChecks.NativeSidebarMultilingualFrozen524();
    return 0;
}
if (only == "native-sidebar-search-ranked")
{
    ChatControlChecks.T3SidebarSearch();
    return 0;
}
if (only == "native-sidebar-updated-id-ties")
{
    ChatControlChecks.NativeSidebarUpdatedIdTies();
    return 0;
}
if (only == "native-sidebar-search-order")
{
    ChatControlChecks.NativeSidebarSearchOrder();
    return 0;
}
if (only == "native-sidebar-numeric-snippet-frozen-816")
{
    ChatControlChecks.NativeSidebarNumericSnippetFrozen816();
    return 0;
}
if (only == "native-sidebar-glob-snippet-frozen-816")
{
    ChatControlChecks.NativeSidebarGlobSnippetFrozen816();
    return 0;
}
if (only == "native-sidebar-search-history")
{
    ChatControlChecks.NativeSidebarSearchHistory();
    return 0;
}
if (only == "native-sidebar-search-retention")
{
    ChatControlChecks.T3NativeSidebarSearchRetention();
    return 0;
}
if (only == "native-sidebar-pointer-press")
{
    ChatControlChecks.T3NativeSidebarPointerPress();
    return 0;
}
if (only == "native-composer-history-trailing-token")
{
    ChatControlChecks.NativeComposerHistoryTrailingToken();
    return 0;
}
if (only == "native-typing-history")
{
    ChatControlChecks.T3NativeTypingHistory();
    return 0;
}
if (only == "native-update-inspector-guard")
{
    ChatControlChecks.NativeUpdateInspectorGuard();
    return 0;
}
if (only == "native-update-same-offer-notice")
{
    ChatControlChecks.UpdateSameOfferNotice();
    return 0;
}
if (only == "native-update-no-offer")
{
    ChatControlChecks.T3NativeUpdateNoOffer();
    return 0;
}
if (only == "native-delayed-route-reveal")
{
    ChatControlChecks.NativeDelayedRouteReveal();
    return 0;
}
if (only == "native-hidden-route-reveal")
{
    ChatControlChecks.NativeHiddenRouteReveal();
    return 0;
}
if (only == "native-scoped-route-reveal")
{
    ChatControlChecks.NativeScopedRouteReveal();
    return 0;
}
if (only == "native-sidebar-in-place-reveal")
{
    ChatControlChecks.T3NativeSidebarInPlaceReveal();
    return 0;
}
if (only == "native-sidebar-selection-rows")
{
    ChatControlChecks.T3NativeSidebarSelectionRows();
    return 0;
}
if (only == "native-settings-keybinding-search")
{
    ChatControlChecks.T3SettingsKeybindingSearch();
    return 0;
}
if (only == "native-launcher-letter-case")
{
    ChatControlChecks.T3NativeLauncherLetterCase();
    return 0;
}
if (only == "native-adaptive-history-prefetch1596")
{
    ChatControlChecks.NativeAdaptiveHistoryPrefetch1596();
    return 0;
}
if (only == "native-adaptive-history-prefetch1596-direct")
{
    ChatControlChecks.NativeAdaptiveHistoryPrefetch1596Direct();
    return 0;
}
if (only == "native-adaptive-history-prefetch1596-guards")
{
    ChatControlChecks.NativeAdaptiveHistoryPrefetch1596Guards();
    return 0;
}
if (only == "native-timeline-detached-prefetch")
{
    ChatControlChecks.NativeTimelineDetachedPrefetch();
    return 0;
}
if (only == "native-timeline-history-prefetch")
{
    ChatControlChecks.T3NativeTimelineHistoryPrefetch();
    return 0;
}
if (only == "native-citation-history-seek")
{
    ChatControlChecks.T3NativeCitationHistorySeek();
    return 0;
}
if (only == "native-provider-local-scope-navigation")
{
    ChatControlChecks.NativeProviderLocalScopeNavigation();
    return 0;
}
if (only == "native-local-provider-last-checked")
{
    ChatControlChecks.NativeLocalProviderLastChecked();
    return 0;
}
if (only == "native-provider-model-rows")
{
    ChatControlChecks.NativeProviderModelRows();
    ChatControlChecks.T3ProviderFormDraftProjection();
    ChatControlChecks.NativeClaudeAutoCompactWindow();
    Console.WriteLine("native provider model rows accepted: stable native row identity, independent SQLite, stale editor and existing provider-form regressions");
    return 0;
}
if (only == "native-claude-auto-compact-window")
{
    ChatControlChecks.NativeClaudeAutoCompactWindow();
    return 0;
}
if (only == "native-provider-form-projection")
{
    ChatControlChecks.T3ProviderFormDraftProjection();
    return 0;
}
if (only == "native-provider-readiness-precedence")
{
    ChatControlChecks.T3ProviderReadinessPrecedence();
    return 0;
}
if (only == "native-distinct-session-homes")
{
    ChatControlChecks.NativeDistinctSessionHomes();
    return 0;
}
if (only == "native-project-import-t3-worktree-sandbox")
{
    ChatControlChecks.NativeProjectImportT3WorktreeSandbox();
    return 0;
}
if (only == "native-project-config-fifo")
{
    ChatControlChecks.NativeProjectConfigFifo();
    return 0;
}
if (only == "native-code-workspace-raw-path")
{
    ChatControlChecks.NativeCodeWorkspaceRawPath();
    return 0;
}
if (only == "native-code-workspace-fallback")
{
    ChatControlChecks.NativeCodeWorkspaceFallback();
    return 0;
}
if (only == "native-root-gitmodules-discovery")
{
    ChatControlChecks.NativeRootGitmodulesDiscovery();
    return 0;
}
if (only == "native-project-import-missing-cwd")
{
    ChatControlChecks.NativeProjectImportMissingCwd();
    return 0;
}
if (only == "native-claude-typed-history-import")
{
    ChatControlChecks.NativeClaudeTypedHistoryImport();
    return 0;
}
if (only == "native-claude-long-history-import")
{
    ChatControlChecks.NativeClaudeLongHistoryImport();
    return 0;
}
if (only == "native-claude-bare-command-import")
{
    ChatControlChecks.NativeClaudeBareCommandImport();
    return 0;
}
if (only == "native-codex-compressed-history")
{
    ChatControlChecks.NativeCodexCompressedHistory();
    return 0;
}
if (only == "native-project-import-grouping")
{
    ChatControlChecks.NativeProjectImportGrouping();
    return 0;
}
if (only == "native-project-import-recent-default")
{
    ChatControlChecks.NativeProjectImportRecentDefault();
    return 0;
}
if (only == "native-project-import-roots")
{
    ChatControlChecks.NativeProjectImportRoots();
    return 0;
}
if (only == "native-provider-panel-device-scope")
{
    ChatControlChecks.T3ProviderPanelDeviceScope();
    return 0;
}
if (only == "native-provider-removal-review")
{
    await ChatControlChecks.T3ProviderRemovalReview();
    return 0;
}
if (only == "native-draft-footer-exact-base")
{
    ChatControlChecks.NativeDetailsDraftWorktreeBase(checkFooterCaption: true);
    return 0;
}
if (only == "native-details-draft-worktree-base")
{
    ChatControlChecks.NativeDetailsDraftWorktreeBase();
    return 0;
}
if (only == "native-draft-base-branch")
{
    ChatControlChecks.T3NativeDraftBaseBranch();
    return 0;
}
if (only == "native-centered-draft-workspace-reopen")
{
    ChatControlChecks.NativeCenteredDraftWorkspaceReopen();
    return 0;
}
if (only == "native-permission-preview-focus")
{
    ChatControlChecks.T3PermissionPreviewFocus();
    return 0;
}
if (only == "native-terminal-hidden-projection")
{
    ChatControlChecks.T3NativeTerminalHiddenProjection();
    return 0;
}
if (only == "native-pr-issue-comment")
{
    ChatControlChecks.NativePrIssueComment();
    Console.WriteLine("Native PR virtual regression: ordinary loaded issue comment reveal accepted.");
    return 0;
}
if (only == "native-pr-summary-leading-comment")
{
    ChatControlChecks.NativePrSummaryLeadingComment();
    return 0;
}
if (only == "native-pr-summary-footnote-boundaries")
{
    ChatControlChecks.NativePrSummaryFootnoteBoundaries();
    return 0;
}
if (only == "native-pr-activity-comment-group")
{
    ChatControlChecks.NativePrActivityCommentGroup(args.Contains("--dark", StringComparer.Ordinal));
    return 0;
}
if (only == "native-pr-activity-comment-group-boundaries")
{
    ChatControlChecks.NativePrActivityCommentGroupBoundaries(args.Contains("--dark", StringComparer.Ordinal));
    return 0;
}
if (only == "native-pr-reading-position")
{
    ChatControlChecks.T3NativePullRequestReadingPosition();
    Console.WriteLine("Native PR virtual regression: ordinary independent reading position accepted.");
    return 0;
}
if (only == "native-terminal-thread-navigation")
{
    ChatControlChecks.NativeTerminalThreadNavigation();
    return 0;
}
if (only == "native-terminal-focus-traversal")
{
    ChatControlChecks.T3NativeTerminalFocusTraversal();
    Console.WriteLine("Native terminal focus traversal regression completed.");
    return 0;
}
if (only == "native-sidebar-modifier-marks")
{
    ChatControlChecks.T3NativeSidebarModifierMarks();
    return 0;
}
if (only == "native-thread-settings-context")
{
    ChatControlChecks.T3NativeThreadSettingsContext();
    return 0;
}
if (only == "native-sidebar-range-marks")
{
    ChatControlChecks.T3NativeSidebarRangeMarks();
    return 0;
}
if (only == "native-terminal-drawer-close-confirm")
{
    ChatControlChecks.NativeTerminalDrawerCloseConfirm();
    return 0;
}
if (only == "native-terminal-display-close")
{
    ChatControlChecks.T3NativeTerminalDisplayClose();
    return 0;
}
if (only == "native-terminal-paste-order")
{
    ChatControlChecks.TerminalPasteOrder();
    return 0;
}
if (only == "native-terminal-word-navigation")
{
    ChatControlChecks.NativeTerminalWordNavigation();
    return 0;
}
if (only == "native-terminal-control-nul")
{
    ChatControlChecks.TerminalControlNul();
    return 0;
}
if (only == "native-terminal-history-attachment")
{
    ChatControlChecks.T3NativeTerminalHistoryAttachment();
    return 0;
}
if (only == "native-panel-terminal-focus-frozen-95")
{
    ChatControlChecks.NativePanelTerminalFocusFrozen95();
    return 0;
}
if (only == "native-panel-terminal-focus-on-close")
{
    ChatControlChecks.T3PanelTerminalFocusOnClose();
    Console.WriteLine("Native existing panel terminal close focus regression completed.");
    return 0;
}
if (only == "native-pr-owned-issue-reference")
{
    ChatControlChecks.NativePullRequestOwnedIssueReference();
    return 0;
}
if (only == "native-pr-prose-code")
{
    ChatControlChecks.T3NativePullRequestProseAndCode();
    return 0;
}
if (only == "native-feed-arrival-order")
{
    ChatControlChecks.T3NativeFeedArrivalOrder();
    return 0;
}
if (only == "native-thread-detail-stream")
{
    ChatControlChecks.T3NativeThreadDetailStream();
    return 0;
}
if (only == "native-failed-trailing-command-disclosure")
{
    ChatControlChecks.NativeFailedTrailingCommandDisclosure();
    return 0;
}
if (only == "native-historical-child-fold1300-direct")
{
    ChatControlChecks.NativeHistoricalChildFold1300Direct();
    return 0;
}
if (only == "native-historical-child-fold1300-ownership")
{
    ChatControlChecks.NativeHistoricalChildFold1300Ownership();
    return 0;
}
if (only == "native-settled-tool-visibility1626-direct")
{
    ChatControlChecks.NativeSettledToolVisibility1626Direct();
    return 0;
}
if (only == "native-settled-hide-all1626-ownership")
{
    ChatControlChecks.NativeSettledHideAll1626Ownership();
    return 0;
}
if (only == "native-settled-hide-all1626")
{
    ChatControlChecks.NativeSettledHideAll1626();
    return 0;
}
if (only == "native-historical-child-fold1300")
{
    ChatControlChecks.NativeHistoricalChildFold1300();
    return 0;
}
if (only == "native-progress-plan1080")
{
    ChatControlChecks.NativeProgressPlan1080();
    return 0;
}
if (only == "native-progress-plan1080-direct")
{
    ChatControlChecks.NativeProgressPlan1080Direct();
    return 0;
}
if (only == "native-feed-progress-disclosure")
{
    ChatControlChecks.T3NativeFeedProgressDisclosure();
    return 0;
}
if (only == "native-repository-draft-scope")
{
    ChatControlChecks.T3NativeRepositoryDraftScope();
    return 0;
}
if (only == "native-feed-failure-group")
{
    ChatControlChecks.T3NativeFeedFailureGroup();
    return 0;
}
if (only == "native-live-thought-frozen-18")
{
    ChatControlChecks.NativeLiveThoughtFrozen18();
    return 0;
}
if (only == "native-compact-reasoning-math")
{
    ChatControlChecks.NativeCompactReasoningMath();
    return 0;
}
if (only == "native-feed-thought-cap")
{
    ChatControlChecks.T3NativeFeedThoughtCap();
    return 0;
}
if (only == "native-ui-language-choices")
{
    ChatControlChecks.T3NativeUiLanguageChoices();
    return 0;
}
if (only == "native-project-setting-repair-guard")
{
    ChatControlChecks.NativeProjectSettingRepairGuard();
    return 0;
}
if (only == "native-project-setting-round-trip")
{
    ChatControlChecks.NativeProjectSettingRoundTrip();
    return 0;
}
if (only == "native-project-action-lifecycle-owner")
{
    ChatControlChecks.NativeProjectActionLifecycleOwner();
    return 0;
}
if (only == "native-lifecycle-output-notice")
{
    ChatControlChecks.NativeLifecycleOutputNotice();
    return 0;
}
if (only == "native-project-action-edit-retains-shortcut")
{
    ChatControlChecks.NativeProjectActionEditRetainsShortcut();
    return 0;
}
if (only == "native-project-action-shortcut")
{
    ChatControlChecks.NativeProjectActionShortcut();
    return 0;
}
if (only == "native-project-action-inherited-save-race")
{
    ChatControlChecks.NativeProjectActionInheritedSaveRace();
    return 0;
}
if (only == "native-project-action-readable-id")
{
    ChatControlChecks.NativeProjectActionReadableId();
    return 0;
}
if (only == "native-checkout-removal-preview")
{
    ChatControlChecks.NativeCheckoutRemovalPreview();
    return 0;
}
if (only == "native-project-action-metadata168")
{
    ChatControlChecks.NativeProjectActionMetadata168();
    return 0;
}
if (only == "native-project-action-delete-review")
{
    ChatControlChecks.NativeProjectActionDeleteReview();
    return 0;
}
if (only == "project-action-role-transfer")
{
    ChatControlChecks.ProjectActionRoleTransfer();
    return 0;
}
if (only == "native-unread-diff-stats")
{
    ChatControlChecks.NativeUnreadDiffStats();
    return 0;
}
if (only == "native-diff-unavailable-not-clean")
{
    ChatControlChecks.DiffUnavailableNotClean();
    return 0;
}
if (only == "native-diff-indentation")
{
    ChatControlChecks.NativeDiffIndentation();
    return 0;
}
if (only == "native-diff-frozen-pure-insertion")
{
    ChatControlChecks.NativeDiffFrozenPureInsertion();
    return 0;
}
if (only == "native-diff-whitespace")
{
    ChatControlChecks.NativeDiffWhitespace();
    return 0;
}
if (only == "diff-file-preview")
{
    ChatControlChecks.DiffFilePreview();
    return 0;
}
if (only == "diff-hidden-refresh")
{
    ChatControlChecks.DiffHunks(hiddenRefresh: true);
    return 0;
}
if (only == "diff-binary-notice")
{
    ChatControlChecks.DiffHunks(binaryNotice: true);
    return 0;
}
if (only == "diff-truncated-tracked")
{
    ChatControlChecks.DiffHunks(truncatedTracked: true);
    return 0;
}
if (only == "diff-oversized-untracked")
{
    ChatControlChecks.DiffHunks(oversizedUntracked: true);
    return 0;
}
if (only == "native-push-ahead")
{
    ChatControlChecks.NativePushAhead();
    return 0;
}
if (only == "native-default-clean-ahead-primary")
{
    ChatControlChecks.NativeDefaultCleanAheadPrimary();
    return 0;
}
if (only == "native-default-publication")
{
    ChatControlChecks.NativeDefaultPublication();
    return 0;
}
if (only == "native-commit-behind")
{
    ChatControlChecks.NativeCommitBehind();
    return 0;
}
if (only == "native-selected-commit-retry")
{
    ChatControlChecks.NativeLiteralCommitSummary(retryFailure: true);
    return 0;
}
if (only == "native-literal-commit-summary")
{
    ChatControlChecks.NativeLiteralCommitSummary();
    return 0;
}
if (only is "native-first-local-commit" or "native-selected-local-commit")
{
    ChatControlChecks.ThreadFirstLocalCommit(existingCommit: only == "native-selected-local-commit");
    return 0;
}
if (only == "native-diff-hunk-note-auto-reopen")
{
    ChatControlChecks.NativeDiffHunkNoteAutoReopen();
    return 0;
}
if (only == "native-diff-review-draft-reference")
{
    ChatControlChecks.NativeDiffReviewDraftReference();
    return 0;
}
if (only == "native-file-review-frozen-46")
{
    ChatControlChecks.NativeFileReviewFrozen46();
    return 0;
}
if (only == "native-file-review-frozen-60")
{
    ChatControlChecks.NativeSourcePatchReview(frozen60: true);
    return 0;
}
if (only == "native-source-patch-review")
{
    ChatControlChecks.NativeSourcePatchReview();
    return 0;
}

if (only == "native-sent-review")
{
    ChatControlChecks.NativeSentReview();
    return 0;
}
if (only == "native-review-draft-submission")
{
    ChatControlChecks.NativeReviewDraftSubmission();
    return 0;
}
if (only == "native-diff-annotation-escape")
{
    ChatControlChecks.DiffHunks(annotationEscape: true);
    return 0;
}
if (only == "native-diff-annotation-escape-from-cancel")
{
    ChatControlChecks.DiffHunks(annotationEscape: true, escapeFromCancel: true);
    return 0;
}
if (only == "diff-hunks")
{
    ChatControlChecks.DiffHunks();
    return 0;
}
if (only == "inspector-dismiss-save-error")
{
    ChatControlChecks.InspectorExistingTextSave(dismissSaveError: true);
    return 0;
}
if (only is "inspector-pending-latest" or "inspector-pending-failure")
{
    ChatControlChecks.InspectorExistingTextSave(pendingStatus: true, pendingFailure: only == "inspector-pending-failure");
    return 0;
}
if (only == "inspector-hide-flush")
{
    ChatControlChecks.InspectorExistingTextSave(hideFlush: true);
    return 0;
}
if (only == "inspector-tab-flush")
{
    ChatControlChecks.InspectorExistingTextSave(tabFlush: true);
    return 0;
}
if (only is "inspector-sidebar-latest" or "inspector-sidebar-conflict" or "inspector-sidebar-reselect" or "inspector-palette-latest")
{
    ChatControlChecks.InspectorExistingTextSave(sidebarNavigation: true,
        sidebarConflict: only == "inspector-sidebar-conflict", sidebarReselect: only == "inspector-sidebar-reselect",
        paletteNavigation: only == "inspector-palette-latest");
    if (only == "inspector-sidebar-latest") Console.WriteLine("Existing guarded sidebar latest route regression completed.");
    if (only == "inspector-sidebar-conflict") Console.WriteLine("Existing guarded sidebar conflict regression completed.");
    return 0;
}
if (only == "native-inspector-window-close")
{
    ChatControlChecks.NativeInspectorWindowClose();
    return 0;
}
if (only == "inspector-thread-navigation-flush")
{
    ChatControlChecks.InspectorExistingTextSave(threadNavigationFlush: true);
    return 0;
}
if (only == "inspector-rejoin-queued-save")
{
    ChatControlChecks.InspectorExistingTextSave(rejoinQueuedSave: true);
    return 0;
}
if (only == "inspector-rejoin-typing-during-save")
{
    ChatControlChecks.InspectorExistingTextSave(rejoinQueuedSave: true, typeWhileSaving: true);
    return 0;
}
if (only == "native-inspector-pending-rejoin-draft")
{
    ChatControlChecks.InspectorExistingTextSave(rejoinQueuedSave: true, typeWhileSaving: true, pendingRejoinDraft: true);
    ChatControlChecks.InspectorExistingTextSave(rejoinQueuedSave: true, typeWhileSaving: true, pendingRejoinDraft: true,
        pendingRejoinConflict: true);
    Console.WriteLine("native inspector pending rejoin accepted: exact retained draft visible before old receipt, no pending write/reload, cancellation and peer retirement, newest physical edit and external conflict preserved");
    return 0;
}
if (only == "native-inspector-pending-rejoin-external-reload")
{
    ChatControlChecks.InspectorExistingTextSave(rejoinQueuedSave: true, typeWhileSaving: true, pendingRejoinDraft: true,
        pendingRejoinExternalReload: true);
    return 0;
}
if (only == "inspector-rejoin-completed-save")
{
    ChatControlChecks.InspectorExistingTextSave(rejoinCompletedSave: true);
    return 0;
}
if (only == "inspector-switch-flush")
{
    ChatControlChecks.InspectorExistingTextSave(switchFlush: true);
    return 0;
}
if (only == "inspector-back-flush")
{
    ChatControlChecks.InspectorExistingTextSave(backFlush: true);
    return 0;
}
if (only == "inspector-close-retains-kept")
{
    ChatControlChecks.InspectorExistingTextSave(closeWithNeighbor: true);
    return 0;
}
if (only == "inspector-close-inflight-save")
{
    ChatControlChecks.InspectorExistingTextSave(closeInFlight: true);
    return 0;
}
if (only == "inspector-cancel-after-autosave")
{
    ChatControlChecks.InspectorExistingTextSave(cancelAfterAutosave: true);
    return 0;
}
if (only == "inspector-text-readonly-retry")
{
    ChatControlChecks.InspectorExistingTextSave(readonlyRetry: true);
    return 0;
}
if (only == "inspector-files-tab-close")
{
    ChatControlChecks.InspectorExistingTextSave(closeTab: true);
    return 0;
}
if (only == "inspector-text-close")
{
    ChatControlChecks.InspectorExistingTextSave(close: true);
    return 0;
}
if (only == "inspector-text-autosave")
{
    ChatControlChecks.InspectorExistingTextSave(autosave: true);
    return 0;
}
if (only == "native-notebook-html-png-output")
{
    ChatControlChecks.NativeNotebookHtmlPngOutput();
    return 0;
}
if (only == "native-notebook-frozen-156")
{
    ChatControlChecks.NativeNotebookFrozen156();
    return 0;
}
if (only == "native-notebook-png-output")
{
    ChatControlChecks.NativeNotebookPngOutput();
    return 0;
}
if (only == "native-docx-oversized-simple-body")
{
    ChatControlChecks.NativeDocxOversizedSimpleBody();
    return 0;
}
if (only == "native-docx-embedded-images")
{
    ChatControlChecks.NativeDocxEmbeddedImages();
    return 0;
}
if (only == "native-docx-stale-preview")
{
    ChatControlChecks.NativeDocxExternalRevision(checkStale: true);
    return 0;
}
if (only == "native-docx-unrelated-change")
{
    ChatControlChecks.NativeDocxUnrelatedChange();
    return 0;
}
if (only == "native-docx-external-revision")
{
    ChatControlChecks.NativeDocxExternalRevision();
    return 0;
}
if (only == "native-inspector-raster-modal")
{
    ChatControlChecks.NativeInspectorRasterModal();
    return 0;
}
if (only == "native-inspector-raster-inline-zoom")
{
    ChatControlChecks.NativeInspectorRasterInlineZoom();
    return 0;
}
if (only == "native-inspector-png-fit-width")
{
    ChatControlChecks.NativeInspectorPngFitWidth();
    return 0;
}
if (only == "native-docx-long-paragraph-near-display-budget")
{
    ChatControlChecks.NativeDocxLongParagraphBoundary(nearDisplayBudget: true);
    return 0;
}
if (only == "native-docx-display-run-prefix")
{
    ChatControlChecks.NativeDocxLongParagraphBoundary(manyDisplayRuns: true);
    return 0;
}
if (only == "native-docx-long-paragraph-boundary")
{
    ChatControlChecks.NativeDocxLongParagraphBoundary();
    return 0;
}
if (only == "native-docx-decimal-lists")
{
    ChatControlChecks.NativeDocxDecimalLists();
    return 0;
}
if (only == "native-docx-literal-header-part")
{
    ChatControlChecks.NativeDocxLiteralHeaderPart();
    return 0;
}
if (only == "native-html-static-table")
{
    ChatControlChecks.NativeHtmlStaticTable();
    return 0;
}
if (only == "native-html-literal-png")
{
    ChatControlChecks.NativeHtmlLiteralPng();
    return 0;
}
if (only == "native-static-html-heading748")
{
    ChatControlChecks.NativeStaticHtmlHeading748();
    return 0;
}
if (only == "native-html-static-table-safety")
{
    ChatControlChecks.NativeHtmlStaticTableSafety();
    return 0;
}
if (only == "native-styled-document-reading-size")
{
    ChatControlChecks.NativeStyledDocumentReadingSize();
    return 0;
}
if (only == "native-docx-files-preview")
{
    ChatControlChecks.NativeDocxFilesPreview();
    return 0;
}
if (only == "native-auto-large-markdown")
{
    ChatControlChecks.NativeAutoLargeMarkdown();
    return 0;
}
if (only == "native-auto-large-markdown-settings")
{
    ChatControlChecks.NativeAutoLargeMarkdown(settingsGesture: true);
    return 0;
}
if (only == "native-local-markdown-table-wrap")
{
    ChatControlChecks.NativeLocalMarkdownTableWrap(large: false);
    return 0;
}
if (only == "native-large-markdown-table-wrap")
{
    ChatControlChecks.NativeLocalMarkdownTableWrap(large: true);
    return 0;
}
if (only == "native-large-markdown-math-section91")
{
    ChatControlChecks.NativeLargeMarkdownMathSection91();
    return 0;
}
if (only == "native-large-markdown-math-bounds91")
{
    ChatControlChecks.NativeLargeMarkdownMathBounds91();
    return 0;
}
if (only == "native-large-markdown-table-section")
{
    ChatControlChecks.NativeLargeMarkdownTableSection();
    return 0;
}
if (only == "native-large-markdown-source-find-ime")
{
    ChatControlChecks.NativeLargeMarkdownSourceFindIme();
    return 0;
}
if (only == "native-large-markdown-find")
{
    ChatControlChecks.NativeLargeMarkdownFind();
    return 0;
}
if (only == "native-large-files-markdown-list-bidi")
{
    ChatControlChecks.NativeLargeFilesMarkdownListBidi();
    return 0;
}
if (only == "native-large-markdown")
{
    ChatControlChecks.NativeLargeMarkdown();
    return 0;
}
if (only == "native-markdown-file-link-lexical-vectors")
{
    ChatControlChecks.NativeMarkdownFileLinkLexicalVectors();
    return 0;
}
if (only == "native-markdown-task-duplicate-frozen")
{
    ChatControlChecks.NativeMarkdownTaskDuplicateFrozen();
    return 0;
}
if (only == "native-markdown-task-offset-vectors")
{
    ChatControlChecks.NativeMarkdownTaskMarkerOffsetVectors();
    return 0;
}
if (only == "native-markdown-task-continuation")
{
    ChatControlChecks.NativeMarkdownTaskSave(continuation: true);
    Console.WriteLine("native markdown task continuation guarded actual save accepted.");
    return 0;
}
if (only == "native-markdown-task-rebind")
{
    ChatControlChecks.NativeMarkdownTaskRebind();
    Console.WriteLine("native markdown task rebind guarded actual save accepted.");
    return 0;
}
if (only == "native-markdown-task-save")
{
    ChatControlChecks.NativeMarkdownTaskSave();
    Console.WriteLine("native markdown task guarded actual save accepted.");
    return 0;
}
if (only == "native-inspector-external-reload-undo")
{
    ChatControlChecks.NativeInspectorExternalReloadUndo();
    return 0;
}
if (only == "native-inspector-reload-undo")
{
    ChatControlChecks.NativeInspectorReloadUndo();
    return 0;
}
if (only == "inspector-existing-text-save")
{
    ChatControlChecks.InspectorExistingTextSave();
    return 0;
}
if (only == "native-shared-checkout-owners")
{
    ChatControlChecks.NativeSharedCheckoutOwners();
    return 0;
}
if (only == "native-fresh-child-busy-checkout")
{
    ChatControlChecks.NativeFreshChildBusyCheckout();
    return 0;
}
if (only == "native-busy-parent-checkout")
{
    ChatControlChecks.NativeBusyParentCheckout();
    return 0;
}
if (only == "thread-shared-checkout-guard")
{
    ChatControlChecks.ThreadSharedCheckoutGuard();
    return 0;
}
if (only == "native-idle-checkout-tracked-worktree")
{
    ChatControlChecks.NativeIdleCheckoutWithTrackedWorktree();
    return 0;
}
if (only == "thread-git-publication")
{
    ChatControlChecks.ThreadGitPublication();
    return 0;
}
if (only == "native-sidebar-subagent-count")
{
    ChatControlChecks.NativeSidebarSubagentCount();
    return 0;
}
if (only == "sidebar-tag-goal")
{
    ChatControlChecks.SidebarTagGoal();
    return 0;
}
if (only == "native-project-favicon-root-color15")
{
    ChatControlChecks.NativeProjectFaviconRootColor15();
    return 0;
}
if (only == "native-project-favicon-root-color15-cache")
{
    ChatControlChecks.NativeProjectFaviconRootColor15Cache();
    return 0;
}
if (only == "native-project-favicon-root-color15-direct")
{
    ChatControlChecks.NativeProjectFaviconRootColor15Direct();
    return 0;
}
if (only == "native-project-inline-percent-png")
{
    ChatControlChecks.NativeProjectInlinePercentPng();
    return 0;
}
if (only == "project-workspace-defaults")
{
    ChatControlChecks.ProjectWorkspaceDefaults();
    return 0;
}
if (only == "orchestration-timing")
{
    ChatControlChecks.OrchestrationTiming();
    return 0;
}
if (only == "terminal-labels")
{
    ChatControlChecks.TerminalLabels();
    return 0;
}
if (only == "pending-background-work")
{
    ChatControlChecks.PendingBackgroundWork();
    return 0;
}
if (only == "desktop-instance-guard")
{
    ChatControlChecks.DesktopInstanceGuard();
    return 0;
}
if (only == "native-preview-address-shortcut")
{
    ChatControlChecks.NativePreviewAddressShortcut();
    return 0;
}
if (only == "native-inspector-file-tab-copy-path")
{
    ChatControlChecks.NativeInspectorFileTabCopyPath();
    return 0;
}
if (only == "native-inspector-file-tab-close-others-clean")
{
    ChatControlChecks.NativeInspectorFileTabCloseOthers(conflict: false);
    return 0;
}
if (only == "native-inspector-file-tab-close-others-conflict")
{
    ChatControlChecks.NativeInspectorFileTabCloseOthers(conflict: true);
    return 0;
}
if (only == "native-inspector-file-tab-middle-close")
{
    ChatControlChecks.NativeInspectorFileTabMiddleClose();
    return 0;
}
if (only == "native-inspector-file-tab-drag")
{
    ChatControlChecks.NativeInspectorFileTabDrag();
    return 0;
}
if (only == "native-inspector-keep-file-open")
{
    ChatControlChecks.NativeInspectorKeepFileOpen();
    return 0;
}
if (only == "native-inspector-tabs")
{
    ChatControlChecks.T3NativeInspectorTabLifecycle();
    ChatControlChecks.T3NativePreviewTabState();
    ChatControlChecks.T3IssueFilterBoundary();
    Console.WriteLine("Native inspector tabs: selection, reorder and independent window state verified.");
    return 0;
}
if (only == "server-settings-favorites")
{
    ChatControlChecks.ServerSettingsFavorites();
    return 0;
}
if (only == "native-model-favorite-double-toggle")
{
    ChatControlChecks.NativeModelFavoriteDoubleToggle();
    return 0;
}
if (only == "native-model-mentions")
{
    ChatControlChecks.NativeModelMentions();
    return 0;
}
if (only == "native-markdown-thread-label")
{
    ChatControlChecks.T3MarkdownThreadLabel();
    return 0;
}

if (only == "native-unsupported-followup-queue")
{
    ChatControlChecks.NativeUnsupportedFollowUpQueue();
    return 0;
}
if (only == "native-local-usage-interval-ownership")
{
    ChatControlChecks.NativeLocalUsageIntervalOwnership();
    ChatControlChecks.NativeLocalUsageCloseReopen();
    ChatControlChecks.LocalUsageWithUnreadableRecords();
    return 0;
}
if (onlyIndex >= 0 && only is not ("messages" or "work" or "composer" or "provider" or "find" or "markdown" or "plan-find" or "streaming-copy" or "touch-actions" or "live-work" or "attachments" or "tool-citation" or "nested-insight" or "plan-export" or "question-collapse" or "reasoning-details" or "chat-browser-links" or "command-syntax" or "context-menu-surface" or "update-dialog-first-open" or "progressive-work" or "scheduled-settings" or "scheduled-targets" or "scheduled-background-lease" or "scheduled-webhook-safety" or "usage-limit" or "provider-retry" or "native-steer" or "sidebar-title" or "runtime-indicators" or "main-window-text-palette" or "window-placement" or "markdown-code-fence" or "picker-shortcut-file" or "project-stash"))
    throw new ArgumentException("Unknown --only test area.");

if (only is null or "messages")
{
    ChatControlChecks.UserMessagePresentationBoundary();
    await ChatControlChecks.SentMessageActions();
}
if (only is null)
{
    ChatControlChecks.T3NativeSidebarRowLayout();
    ChatControlChecks.T3NativeSettledShelfOrdering();
    ChatControlChecks.T3MarkdownTableCsv();
    ChatControlChecks.T3MarkdownTableForChat();
}
if (only is null or "work")
{
    ChatControlChecks.T3NativeWorkLogFileCount();
    ChatControlChecks.WorkDisclosure();
}
if (only is null or "live-work") ChatControlChecks.LiveWorkDisclosure();
if (only is null or "streaming-copy") await ChatControlChecks.StreamingCopyBoundary();
if (only is null) ChatControlChecks.NativeCodexArtifactTemplateDraft();
if (only is null or "touch-actions") await ChatControlChecks.MessageActionsTouch();
if (only is null or "attachments") ChatControlChecks.SentAttachmentCards();
if (only is null or "tool-citation") ChatControlChecks.ToolCitation();
if (only is null or "composer")
{
    ChatControlChecks.ComposerSlashMenu();
    ChatControlChecks.T3NativeComposerTextDirection();
    ChatControlChecks.T3PiThinkingLabels();
    ChatControlChecks.T3NativeComposerPlainPaste();
    ChatControlChecks.T3NativeComposerFooterLayout();
    ChatControlChecks.ComposerSend();
}
if (only is null) ChatControlChecks.NativeComposerPdfPaste();
if (only is null or "composer") ChatControlChecks.ComposerAttachmentImport();
if (only is null or "provider") ChatControlChecks.ProviderPanels();
if (only is null or "find") ChatControlChecks.FindFeedback();
if (only is null or "plan-find")
{
    ChatControlChecks.PlanDisclosure();
    ChatControlChecks.PlanFind();
}
if (only is null or "markdown")
{
    ChatControlChecks.T3NativeFenceClosure();
    ChatControlChecks.T3NativeMarkdownRememberedText();
    ChatControlChecks.StreamedInsights();
}
if (only is null)
{
    ChatControlChecks.T3NativeDiffReadingPosition();
    ChatControlChecks.T3TimelineNewTurnAnchor();
}
if (only is null or "nested-insight") ChatControlChecks.NestedInsights();
if (only is null or "plan-export") await ChatControlChecks.PlanExport();
if (only is null or "question-collapse")
{
    ChatControlChecks.QuestionAttachmentDraftBoundary();
    ChatControlChecks.QuestionCollapse();
}
if (only is null or "reasoning-details") ChatControlChecks.ReasoningDetails();
if (only is null or "chat-browser-links") ChatControlChecks.ChatBrowserLinks();
if (only is null or "command-syntax") await ChatControlChecks.CommandSyntaxColors();
if (only is null or "context-menu-surface") ChatControlChecks.ContextMenuSurface();
if (only is null)
{
    ChatControlChecks.T3NativeContextMenuKeyboard();
    ChatControlChecks.T3NativeContextMenuRequest();
    ChatControlChecks.T3NativeSidebarLayout();
    ChatControlChecks.T3NativeDiffOrder();
    ChatControlChecks.T3NativeImageDraftRetention();
    ChatControlChecks.T3WorkspaceEntryLabelFilter();
    ChatControlChecks.T3NativeInspectorExplicitReopen();
    ChatControlChecks.T3NativeThreadToolbarNavigation();
    ChatControlChecks.T3BuiltInPaletteContrast();
    ChatControlChecks.T3NativeExpandedImage();
    ChatControlChecks.T3NativeAttachmentImagePlaceholder();
    ChatControlChecks.T3NativeLiteralContextUndo();
    ChatControlChecks.T3AttachmentPreviewSizing();
    ChatControlChecks.T3NativeCatalogSelectionBoundary();
    ChatControlChecks.T3NativeComposerListLiteral();
    ChatControlChecks.T3SubagentHistoryPresentation();
    ChatControlChecks.T3UpdateRetryPresentation();
    ChatControlChecks.T3NativePendingQuestionNavigation();
    ChatControlChecks.T3NativeDraftReviewCancelBoundary();
    ChatControlChecks.NativeSidebarDemoMetadata();
    ChatControlChecks.T3ThreadPullRequestIndicator();
    ChatControlChecks.T3NativePaletteComposition();
    ChatControlChecks.T3NativeChatCanvasLayout();
    ChatControlChecks.T3NativeChatCanvasRepeatedMeasure();
    ChatControlChecks.T3NativeTerminalFocus();
    ChatControlChecks.T3NativeInspectorFocusBoundaries();
    ChatControlChecks.T3NativeFileMenuPresentation();
    ChatControlChecks.T3IssueFilterBoundary();
    ChatControlChecks.T3PickerReasoningBars();
}
if (only is null or "update-dialog-first-open")
{
    ChatControlChecks.T3GeneratedReleaseNotes();
    ChatControlChecks.NativeHtmlReleaseNotes();
    ChatControlChecks.UpdateDialogFirstOpen();
}
if (only is null or "progressive-work") ChatControlChecks.ProgressiveWorkDisclosure();
if (only is null or "scheduled-settings") ChatControlChecks.ScheduledSettings();
if (only is null or "scheduled-targets") ChatControlChecks.ScheduledTargets();
if (only is null or "scheduled-background-lease") ChatControlChecks.ScheduledBackgroundLease();
if (only is null or "scheduled-webhook-safety") ChatControlChecks.ScheduledWebhookSafety().GetAwaiter().GetResult();
if (only is null or "usage-limit")
{
    ChatControlChecks.T3UsageResetCalendarDay();
    ChatControlChecks.UsageLimitHistory();
    ChatControlChecks.UsageLimitSettings();
    ChatControlChecks.LocalUsageWithUnreadableRecords();
    ChatControlChecks.UsageLimitComposer();
}
if (only is null or "provider-retry") ChatControlChecks.ProviderRetryTimeline();
if (only is null or "native-steer") ChatControlChecks.NativeSteerTimeline();
if (only is null or "sidebar-title")
{
    ChatControlChecks.T3SidebarStableNavigation();
    ChatControlChecks.T3NativeSidebarRenameFocus();
    ChatControlChecks.T3NativeSidebarRenameFocus(activateWithSpace: true);
    ChatControlChecks.T3NativeSidebarRenameFocus(submenuLevels: true);
    ChatControlChecks.T3NativeSidebarRenameFocus(keyboardRequest: true);
    ChatControlChecks.SidebarTitleForeground();
}
if (only is null) ChatControlChecks.T3TimelineWheelRouting();
if (only is null or "runtime-indicators")
{
    ChatControlChecks.T3HandoffModelAliases();
    ChatControlChecks.RuntimeIndicators();
    ChatControlChecks.HostPressureWarning();
}
if (only is null or "main-window-text-palette")
{
    ChatControlChecks.T3NativeThemeBootChoice();
    ChatControlChecks.T3NativeUiLanguageChoices();
    ChatControlChecks.T3NativeThemeHooks();
    ChatControlChecks.MainWindowTextPalette();
}
if (only is null or "window-placement") ChatControlChecks.WindowPlacement();
if (only is null or "markdown-code-fence")
{
    await ChatControlChecks.T3NativeMarkdownFenceClipboard();
    await ChatControlChecks.MarkdownCodeFence();
}
if (only is null or "picker-shortcut-file")
{
    ChatControlChecks.T3ShortcutInlineHelp();
    ChatControlChecks.PickerShortcutFileImport();
}
if (only is null)
{
    ChatControlChecks.T3NativeDiffRefresh();
    ChatControlChecks.T3NativeDiffDisclosure();
}
if (only is null or "project-stash") ChatControlChecks.ProjectStash();
Console.WriteLine("Chat controls passed (" + Application.Current.RequestedThemeVariant + ").");
return 0;
