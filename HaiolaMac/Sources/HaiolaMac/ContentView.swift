import SwiftUI
import AppKit

struct ContentView: View {
    @StateObject private var runner = ConversionRunner()
    @State private var inputURL: URL?
    @State private var outputURL: URL?
    @State private var languageId: String = ""
    @State private var translationId: String = ""

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            Text("Haiola Bible Converter")
                .font(.title2).bold()
            Text("Converts USFM or USFX Scripture text into SQL, HTML, and verse-per-line plain text (with book/chapter/verse reference).")
                .font(.subheadline)
                .foregroundStyle(.secondary)

            GroupBox {
                VStack(alignment: .leading, spacing: 10) {
                    pathRow(title: "Input folder (USFM files, or a folder containing usfx.xml)", url: inputURL) {
                        chooseFolder { inputURL = $0 }
                    }
                    pathRow(title: "Output folder", url: outputURL) {
                        chooseFolder { outputURL = $0 }
                    }
                    HStack(alignment: .top, spacing: 20) {
                        VStack(alignment: .leading, spacing: 4) {
                            Text("Language ID").font(.caption).foregroundStyle(.secondary)
                            TextField("e.g. eng", text: $languageId)
                                .textFieldStyle(.roundedBorder)
                                .frame(width: 120)
                        }
                        VStack(alignment: .leading, spacing: 4) {
                            Text("Translation ID (optional)").font(.caption).foregroundStyle(.secondary)
                            TextField("defaults to language ID", text: $translationId)
                                .textFieldStyle(.roundedBorder)
                                .frame(width: 220)
                        }
                    }
                }
                .padding(8)
            }

            HStack(spacing: 12) {
                if runner.isRunning {
                    Button(role: .destructive, action: runner.cancel) {
                        HStack(spacing: 6) {
                            ProgressView().controlSize(.small)
                            Text("Cancel")
                        }
                    }
                    .buttonStyle(.bordered)
                } else {
                    Button("Convert", action: convert)
                        .disabled(!canConvert)
                        .buttonStyle(.borderedProminent)
                }

                if let result = runner.lastResult {
                    switch result {
                    case .success:
                        Label("Done", systemImage: "checkmark.circle.fill")
                            .foregroundStyle(.green)
                        Button("Reveal in Finder") {
                            if let outputURL {
                                NSWorkspace.shared.activateFileViewerSelecting([outputURL])
                            }
                        }
                    case .failure:
                        Label("Finished with errors — see log below", systemImage: "exclamationmark.triangle.fill")
                            .foregroundStyle(.orange)
                    case .cancelled:
                        Label("Cancelled — output may be incomplete", systemImage: "xmark.circle.fill")
                            .foregroundStyle(.secondary)
                        if let outputURL {
                            Button("Reveal in Finder") {
                                NSWorkspace.shared.activateFileViewerSelecting([outputURL])
                            }
                        }
                    }
                }
            }

            HStack {
                Text("Log")
                    .font(.caption).foregroundStyle(.secondary)
                if runner.totalLineCount > runner.logLines.count {
                    Text("(showing last \(runner.logLines.count) of \(runner.totalLineCount) lines)")
                        .font(.caption)
                        .foregroundStyle(.secondary)
                }
            }
            ScrollViewReader { proxy in
                ScrollView {
                    // LazyVStack so the view hierarchy for the log stays cheap even though
                    // ConversionRunner already caps how many lines are kept around.
                    LazyVStack(alignment: .leading, spacing: 2) {
                        ForEach(Array(runner.logLines.enumerated()), id: \.offset) { index, line in
                            Text(line)
                                .font(.system(.caption, design: .monospaced))
                                .textSelection(.enabled)
                                .id(index)
                        }
                    }
                    .frame(maxWidth: .infinity, alignment: .leading)
                    .padding(6)
                }
                .background(Color(nsColor: .textBackgroundColor))
                .overlay(RoundedRectangle(cornerRadius: 4).stroke(Color.gray.opacity(0.3)))
                .onChange(of: runner.logLines.count) { _, _ in
                    if let last = runner.logLines.indices.last {
                        proxy.scrollTo(last, anchor: .bottom)
                    }
                }
            }
        }
        .padding(20)
        .frame(minWidth: 640, minHeight: 480)
    }

    private var canConvert: Bool {
        inputURL != nil && outputURL != nil && languageId.trimmingCharacters(in: .whitespaces).count >= 3
    }

    private func convert() {
        guard let inputURL, let outputURL else { return }
        runner.run(
            input: inputURL,
            output: outputURL,
            languageId: languageId.trimmingCharacters(in: .whitespaces),
            translationId: translationId.trimmingCharacters(in: .whitespaces)
        )
    }

    private func chooseFolder(_ completion: @escaping (URL) -> Void) {
        let panel = NSOpenPanel()
        panel.canChooseFiles = false
        panel.canChooseDirectories = true
        panel.canCreateDirectories = true
        panel.allowsMultipleSelection = false
        panel.prompt = "Choose"
        if panel.runModal() == .OK, let url = panel.url {
            completion(url)
        }
    }

    @ViewBuilder
    private func pathRow(title: String, url: URL?, action: @escaping () -> Void) -> some View {
        VStack(alignment: .leading, spacing: 4) {
            Text(title).font(.caption).foregroundStyle(.secondary)
            HStack {
                Text(url?.path ?? "Not selected")
                    .lineLimit(1)
                    .truncationMode(.middle)
                    .foregroundStyle(url == nil ? .secondary : .primary)
                Spacer()
                Button("Choose…", action: action)
            }
        }
    }
}
