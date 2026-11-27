import CoreGraphics
import YingchuiProtocol

/// 补全触控板滚动的配套事件；应用商店轮播只收到 scrollWheel 时不会接管横移。
enum MacTouchScrollGesture {
    // Quartz 未公开这些字段的名称，将兼容字段集中在此，避免散落到输入处理逻辑。
    private static let gestureType = CGEventType(rawValue: 29)!
    private static let subtype = CGEventField(rawValue: 110)!
    private static let deltaX = CGEventField(rawValue: 116)!
    private static let deltaY = CGEventField(rawValue: 119)!
    private static let phaseField = CGEventField(rawValue: 132)!

    static func event(for scroll: CGEvent, phase: RemoteScrollPhase) throws -> CGEvent? {
        // 手指离开后只发送惯性滚动，不再生成接触手势。
        guard !phase.isMomentum else { return nil }
        guard let gesture = CGEvent(source: nil) else { throw MacTouchEventFactory.TouchError.creation }
        gesture.type = gestureType
        gesture.location = scroll.location
        gesture.flags = scroll.flags
        gesture.timestamp = scroll.timestamp
        gesture.setIntegerValueField(subtype, value: 6)
        gesture.setDoubleValueField(deltaX, value: Double(scroll.getIntegerValueField(.scrollWheelEventPointDeltaAxis2)))
        gesture.setDoubleValueField(deltaY, value: Double(scroll.getIntegerValueField(.scrollWheelEventPointDeltaAxis1)))
        gesture.setIntegerValueField(phaseField, value: scroll.getIntegerValueField(.scrollWheelEventScrollPhase))
        return gesture
    }
}
