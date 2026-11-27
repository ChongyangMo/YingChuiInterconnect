import Foundation

public struct RemoteDesktopWindow: Codable, Equatable, Identifiable, Sendable {
    public let id: String
    public let title: String
    public let isOnPad: Bool
    public let canRestore: Bool
    public var isValid: Bool { !id.isEmpty && id.count <= 128 && !title.isEmpty && title.count <= 512 }
}

public struct RemoteCaptureDisplay: Codable, Equatable, Identifiable, Sendable {
    public let id: String
    public let title: String
    public let width: Int
    public let height: Int
    public let isPrimary: Bool
    public let isVirtual: Bool
    public let isOverview: Bool

    public init(id: String, title: String, width: Int, height: Int,
                isPrimary: Bool = false, isVirtual: Bool = false, isOverview: Bool = false) {
        self.id = id; self.title = title; self.width = width; self.height = height
        self.isPrimary = isPrimary; self.isVirtual = isVirtual; self.isOverview = isOverview
    }
    public var isValid: Bool {
        !id.isEmpty && id.count <= 128 && !title.isEmpty && title.count <= 64
            && (2...32_768).contains(width) && (2...32_768).contains(height)
    }
}
