import Foundation

public enum RemoteHostPlatform: String, Codable, Sendable {
    case mac, windows
    public var title: String { self == .windows ? "Windows" : "Mac" }
    public var symbol: String { self == .windows ? "pc" : "macmini" }
}

/// 未声明平台的旧版主机沿用 Mac 行为；新平台按实际能力开放功能。
public struct RemoteHostCapabilities: Equatable, Sendable {
    public let platform: RemoteHostPlatform
    public let audio: Bool
    public let displayModes: Bool
    public var stageManager: Bool { platform == .mac }
    public init(platform: String? = nil, audio: Bool? = nil, displayModes: Bool? = nil) {
        self.platform = RemoteHostPlatform(rawValue: platform ?? "mac") ?? .mac
        self.audio = audio ?? (self.platform == .mac)
        self.displayModes = displayModes ?? (self.platform == .mac)
    }
}
