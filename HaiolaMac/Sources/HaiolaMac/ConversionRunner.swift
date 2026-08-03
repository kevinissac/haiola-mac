import Foundation

@MainActor
final class ConversionRunner: ObservableObject {
    enum Outcome {
        case success
        case failure
        case cancelled
    }

    /// Cap on retained log lines. Large real-world projects can produce a lot of output; without a
    /// cap the log array (and the SwiftUI view rendering it) grows without bound, which is what was
    /// driving the app's runaway memory use and unresponsiveness on big Bibles.
    private static let maxLogLines = 500

    @Published private(set) var logLines: [String] = []
    @Published private(set) var isRunning = false
    @Published private(set) var lastResult: Outcome?
    @Published private(set) var totalLineCount = 0

    private var process: Process?
    private var cancelRequested = false

    /// Path to the bundled, self-contained conversion engine binary, expected at
    /// Haiola.app/Contents/Resources/engine/haiola-convert.
    private func engineURL() -> URL? {
        Bundle.main.resourceURL?.appendingPathComponent("engine/haiola-convert")
    }

    func run(input: URL, output: URL, languageId: String, translationId: String) {
        guard let enginePath = engineURL(), FileManager.default.fileExists(atPath: enginePath.path) else {
            logLines = ["ERROR: bundled conversion engine not found. This build is missing its Resources/engine payload."]
            lastResult = .failure
            return
        }

        logLines.removeAll()
        totalLineCount = 0
        lastResult = nil
        isRunning = true
        cancelRequested = false

        let proc = Process()
        proc.executableURL = enginePath
        var args = ["--input", input.path, "--output", output.path, "--language-id", languageId]
        if !translationId.isEmpty {
            args += ["--translation-id", translationId]
        }
        proc.arguments = args

        let pipe = Pipe()
        proc.standardOutput = pipe
        proc.standardError = pipe

        pipe.fileHandleForReading.readabilityHandler = { [weak self] handle in
            let data = handle.availableData
            guard !data.isEmpty, let text = String(data: data, encoding: .utf8) else { return }
            Task { @MainActor in
                self?.appendOutput(text)
            }
        }

        proc.terminationHandler = { [weak self] p in
            Task { @MainActor in
                pipe.fileHandleForReading.readabilityHandler = nil
                self?.isRunning = false
                if self?.cancelRequested == true {
                    self?.lastResult = .cancelled
                } else {
                    self?.lastResult = p.terminationStatus == 0 ? .success : .failure
                }
                self?.process = nil
            }
        }

        do {
            try proc.run()
            process = proc
        } catch {
            logLines.append("ERROR: failed to launch engine: \(error.localizedDescription)")
            isRunning = false
            lastResult = .failure
        }
    }

    /// Stops an in-progress conversion. The engine has no cooperative cancellation hook (it's a
    /// short-lived one-shot CLI process, not a long-running service with a check-in point), so this
    /// is a hard terminate - any partially written output files are left as-is.
    func cancel() {
        guard let process, isRunning else { return }
        cancelRequested = true
        logLines.append("Cancelling…")
        process.terminate()
    }

    private func appendOutput(_ text: String) {
        let lines = text.split(separator: "\n", omittingEmptySubsequences: true)
        totalLineCount += lines.count
        logLines.append(contentsOf: lines.map(String.init))
        if logLines.count > Self.maxLogLines {
            logLines.removeFirst(logLines.count - Self.maxLogLines)
        }
    }
}
