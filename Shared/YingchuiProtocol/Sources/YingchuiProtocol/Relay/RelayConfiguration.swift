import Foundation

public struct RelayConfiguration: Codable, Equatable, Sendable {
    public static let defaultServerBaseURL = "https://link.intrying.com"

    public let enabled: Bool
    public let serverBaseURL: String

    public init(enabled: Bool = true, serverBaseURL: String = Self.defaultServerBaseURL) {
        self.enabled = enabled
        self.serverBaseURL = serverBaseURL
    }

    public var validatedBaseURL: URL? {
        guard let url = URL(string: serverBaseURL.trimmingCharacters(in: .whitespacesAndNewlines)),
              url.scheme == "https",
              let host = url.host, !host.isEmpty,
              url.user == nil, url.password == nil,
              url.query == nil, url.fragment == nil else {
            return nil
        }
        return url
    }

    public func webSocketURL(path: String, queryItems: [URLQueryItem] = []) -> URL? {
        guard let base = validatedBaseURL,
              var components = URLComponents(url: base, resolvingAgainstBaseURL: false) else {
            return nil
        }
        components.scheme = "wss"
        components.path = path
        components.queryItems = queryItems.isEmpty ? nil : queryItems
        return components.url
    }

    public static func fileURL() throws -> URL {
        let directory = try FileManager.default.url(
            for: .applicationSupportDirectory,
            in: .userDomainMask,
            appropriateFor: nil,
            create: true
        )
        .appendingPathComponent(Bundle.main.bundleIdentifier ?? "com.yingchui.interconnect")
        .appendingPathComponent("Transport")
        try FileManager.default.createDirectory(at: directory, withIntermediateDirectories: true)
        return directory.appendingPathComponent("relay.json")
    }

    public static func load() throws -> Self {
        let file = try fileURL()
        if !FileManager.default.fileExists(atPath: file.path) {
            let initial = Self()
            try save(initial)
            return initial
        }
        let value = try JSONDecoder().decode(Self.self, from: Data(contentsOf: file))
        guard value.validatedBaseURL != nil else {
            throw RelayError.invalidConfiguration("中继服务器地址无效，必须为合法 HTTPS 地址")
        }
        return value
    }

    public static func save(_ configuration: Self) throws {
        guard configuration.validatedBaseURL != nil else {
            throw RelayError.invalidConfiguration("中继服务器地址无效，必须为合法 HTTPS 地址")
        }
        let file = try fileURL()
        let encoder = JSONEncoder()
        encoder.outputFormatting = [.prettyPrinted, .sortedKeys]
        try encoder.encode(configuration).write(to: file, options: .atomic)
    }
}
