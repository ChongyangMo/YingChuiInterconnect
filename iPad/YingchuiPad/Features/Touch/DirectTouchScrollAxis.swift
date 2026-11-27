import CoreGraphics

enum DirectTouchScrollAxis: Equatable {
    case undecided, horizontal, vertical, free

    func resolving(_ movement: CGPoint) -> Self {
        guard self == .undecided else { return self }
        let x = abs(movement.x), y = abs(movement.y)
        guard max(x, y) >= 6 else { return .undecided }
        if x >= y * 1.8 { return .horizontal }
        if y >= x * 1.8 { return .vertical }
        return .free
    }

    func project(_ delta: CGPoint) -> CGPoint {
        switch self {
        case .horizontal: CGPoint(x: delta.x, y: 0)
        case .vertical: CGPoint(x: 0, y: delta.y)
        case .undecided, .free: delta
        }
    }
}
