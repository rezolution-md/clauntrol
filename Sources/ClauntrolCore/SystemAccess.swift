import Foundation

/// Reads and writes the Claude Code login through `/usr/bin/security`, the same way the
/// command-line tool does, so the Keychain item keeps its existing access rules.
public struct SecurityCLIStore: CredentialStore {
    public static let claudeCodeService = "Claude Code-credentials"
    private let service: String
    private let account: String

    public init(service: String = SecurityCLIStore.claudeCodeService, account: String = NSUserName()) {
        self.service = service
        self.account = account
    }

    public struct Failed: Error {}

    public func read() throws -> Data {
        let out = try run(arguments: ["find-generic-password", "-a", account, "-s", service, "-w"], input: nil)
        let text = String(decoding: out, as: UTF8.self).trimmingCharacters(in: .whitespacesAndNewlines)
        guard !text.isEmpty else { throw Failed() }
        return Data(text.utf8)
    }

    public func write(_ data: Data) throws {
        // The value goes over standard input as hex so it never shows up in the process list.
        let hex = data.map { String(format: "%02x", $0) }.joined()
        let command = "add-generic-password -U -a \"\(account)\" -s \"\(service)\" -X \"\(hex)\"\n"
        if command.utf8.count < 4000 {
            _ = try run(arguments: ["-i"], input: Data(command.utf8))
        } else {
            // `security -i` cuts lines at 4096 bytes, so a large item has to go as an argument.
            _ = try run(arguments: ["add-generic-password", "-U", "-a", account, "-s", service, "-X", hex], input: nil)
        }
    }

    private func run(arguments: [String], input: Data?) throws -> Data {
        let process = Process()
        process.executableURL = URL(fileURLWithPath: "/usr/bin/security")
        process.arguments = arguments
        let stdout = Pipe(), stdin = Pipe()
        process.standardOutput = stdout
        process.standardError = FileHandle.nullDevice
        process.standardInput = stdin
        try process.run()
        if let input { stdin.fileHandleForWriting.write(input) }
        try? stdin.fileHandleForWriting.close()
        let out = stdout.fileHandleForReading.readDataToEndOfFile()
        process.waitUntilExit()
        guard process.terminationStatus == 0 else { throw Failed() }
        return out
    }
}

public struct URLSessionHTTP: HTTP {
    public init() {}
    public func send(_ request: URLRequest) async throws -> (Data, Int) {
        var request = request
        request.timeoutInterval = 20
        let (data, response) = try await URLSession.shared.data(for: request)
        return (data, (response as? HTTPURLResponse)?.statusCode ?? 0)
    }
}
