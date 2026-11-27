import UIKit
import XCTest
import YingchuiProtocol
@testable import YingchuiPad

@MainActor
final class LeftEdgeGestureTests: XCTestCase {
    private func input() -> DirectTouchInteraction {
        let input = DirectTouchInteraction()
        input.size = CGSize(width: 400, height: 300)
        input.aspectRatio = 4.0 / 3
        return input
    }

    func testEdgeTapSnapsPointerToZeroWithoutClickAndNextTapCanSelectApp() {
        let input = input()
        let pan = DirectTouchFingerPan(interaction: input)
        var events: [RemoteTouchInput] = []
        input.onSend = { events.append($0) }
        pan.tap(at: CGPoint(x: 3, y: 150), isFinger: true, braking: false)
        XCTAssertEqual(events.map(\.phase), [.hover])
        XCTAssertEqual(events.last?.x, 0)
        XCTAssertEqual(events.last?.y, 0.5)
        pan.tap(at: CGPoint(x: 90, y: 150), isFinger: true, braking: false)
        XCTAssertEqual(events.map(\.phase), [.hover, .tap])
        XCTAssertEqual(events.last?.x, 0.225)
    }

    func testPencilAndMenuDockTapsKeepTheirOriginalClicks() {
        let input = input()
        let pan = DirectTouchFingerPan(interaction: input)
        var events: [RemoteTouchInput] = []
        input.onSend = { events.append($0) }
        pan.tap(at: CGPoint(x: 10, y: 150), isFinger: false, braking: false)
        pan.tap(at: CGPoint(x: 10, y: 20), isFinger: true, braking: false)
        pan.tap(at: CGPoint(x: 10, y: 280), isFinger: true, braking: false)
        XCTAssertEqual(events.map(\.phase), [.tap, .tap, .tap])
        XCTAssertTrue(events.allSatisfy { $0.x == 0.025 })
    }

    func testRightSwipeFromEdgeRevealsOnceWithoutScrollingOrMomentum() {
        let input = input()
        let pan = DirectTouchFingerPan(interaction: input)
        var events: [RemoteTouchInput] = []
        input.onSend = { events.append($0) }
        pan.begin(at: CGPoint(x: 14, y: 150), translation: CGPoint(x: 9, y: 1))
        XCTAssertTrue(events.isEmpty)
        pan.update(translation: CGPoint(x: 24, y: 3))
        pan.update(translation: CGPoint(x: 90, y: 4))
        pan.end(translation: CGPoint(x: 110, y: 4), velocity: CGPoint(x: 1000, y: 0), allowsMomentum: true)
        XCTAssertEqual(events.map(\.phase), [.hover])
        XCTAssertEqual(events.last?.x, 0)
        XCTAssertFalse(input.fingerScroll.isActive)
    }

    func testVerticalScrollFromEdgeRetainsInitialMovement() {
        let input = input()
        let pan = DirectTouchFingerPan(interaction: input)
        var events: [RemoteTouchInput] = []
        input.onSend = { events.append($0) }
        pan.begin(at: CGPoint(x: 10, y: 150), translation: CGPoint(x: 2, y: 9))
        pan.update(translation: CGPoint(x: 2, y: 20))
        pan.end(translation: CGPoint(x: 2, y: 20), velocity: .zero, allowsMomentum: false)
        XCTAssertTrue(events.allSatisfy { $0.phase == .scroll })
        XCTAssertEqual(events.reduce(0) { $0 + ($1.deltaY ?? 0) }, 30)
        XCTAssertEqual(events.reduce(0) { $0 + ($1.deltaX ?? 0) }, 0)
        XCTAssertEqual(events.last?.scrollPhase, .ended)
    }

    func testRightSwipeAwayFromEdgeStillScrollsPage() {
        let input = input()
        let pan = DirectTouchFingerPan(interaction: input)
        var events: [RemoteTouchInput] = []
        input.onSend = { events.append($0) }
        pan.begin(at: CGPoint(x: 100, y: 150), translation: CGPoint(x: 24, y: 0))
        pan.end(translation: CGPoint(x: 24, y: 0), velocity: .zero, allowsMomentum: false)
        XCTAssertTrue(events.allSatisfy { $0.phase == .scroll })
        XCTAssertEqual(events.reduce(0) { $0 + ($1.deltaX ?? 0) }, 36)
    }

    func testShortRightSwipeFallsBackToScrollWithoutLosingMovement() {
        let input = input()
        let pan = DirectTouchFingerPan(interaction: input)
        var events: [RemoteTouchInput] = []
        input.onSend = { events.append($0) }
        pan.begin(at: CGPoint(x: 10, y: 150), translation: CGPoint(x: 8, y: 0))
        pan.end(translation: CGPoint(x: 12, y: 0), velocity: .zero, allowsMomentum: false)
        XCTAssertTrue(events.allSatisfy { $0.phase == .scroll })
        XCTAssertEqual(events.reduce(0) { $0 + ($1.deltaX ?? 0) }, 18)
    }

    func testCancelledPendingGestureCannotRevealOnLateMovement() {
        let input = input()
        let pan = DirectTouchFingerPan(interaction: input)
        var events: [RemoteTouchInput] = []
        input.onSend = { events.append($0) }
        pan.begin(at: CGPoint(x: 10, y: 150), translation: CGPoint(x: 8, y: 0))
        pan.cancel()
        pan.update(translation: CGPoint(x: 50, y: 0))
        pan.end(translation: CGPoint(x: 60, y: 0), velocity: .zero, allowsMomentum: true)
        XCTAssertTrue(events.isEmpty)
    }

    func testEdgeTargetFollowsVideoBoundsAndExcludesBlackBarsAndCorners() {
        let size = CGSize(width: 400, height: 300)
        XCTAssertTrue(DirectTouchEdgeGesture.contains(CGPoint(x: 55, y: 150), size: size, aspectRatio: 1))
        for point in [CGPoint(x: 20, y: 150), CGPoint(x: 96, y: 150), CGPoint(x: 55, y: 20), CGPoint(x: 55, y: 280)] {
            XCTAssertFalse(DirectTouchEdgeGesture.contains(point, size: size, aspectRatio: 1))
        }
        XCTAssertFalse(DirectTouchEdgeGesture.contains(.zero, size: .zero, aspectRatio: 1))
        var gesture = DirectTouchEdgeGesture(start: CGPoint(x: 10, y: 150), size: size, aspectRatio: 4.0 / 3)
        XCTAssertEqual(gesture.update(translation: CGPoint(x: 2, y: -10)), .scrolling)
        XCTAssertEqual(gesture.update(translation: CGPoint(x: 80, y: -10)), .scrolling)
    }

    func testRevealingStopsMomentumEvenWhenTapWasUsedForBraking() {
        let input = input()
        let pan = DirectTouchFingerPan(interaction: input)
        var events: [RemoteTouchInput] = []
        input.onSend = { events.append($0) }
        input.beginFingerScroll(at: CGPoint(x: 100, y: 150))
        input.moveFingerScroll(by: CGPoint(x: 0, y: 10))
        input.fingerScroll.end(velocity: CGPoint(x: 0, y: 1000), allowsMomentum: true, now: 10)
        pan.tap(at: CGPoint(x: 3, y: 150), isFinger: true, braking: true)
        XCTAssertEqual(events.suffix(2).map(\.phase), [.scroll, .hover])
        XCTAssertEqual(events.dropLast().last?.scrollPhase, .ended)
        XCTAssertFalse(input.fingerScroll.isActive)
    }

    func testActiveLongPressDragCannotBeHijackedByEdgeReveal() {
        let input = input()
        var events: [RemoteTouchInput] = []
        input.onSend = { events.append($0) }
        input.beginHold(at: CGPoint(x: 10, y: 150))
        input.moveHold(to: CGPoint(x: 40, y: 150))
        XCTAssertFalse(input.revealLeftEdge(at: CGPoint(x: 10, y: 150)))
        input.endHold()
        XCTAssertEqual(events.map(\.phase), [.hover, .dragBegan, .dragMoved, .dragEnded])
    }

    func testBrowserToolbarAndFormerWideEdgeTapsKeepTheirOriginalTargets() {
        for size in [CGSize(width: 1112, height: 834), CGSize(width: 834, height: 1112)] {
            let input = DirectTouchInteraction()
            input.size = size
            input.aspectRatio = 4.0 / 3
            let rect = DirectTouchGeometry.contentRect(in: size, aspectRatio: input.aspectRatio)!
            let pan = DirectTouchFingerPan(interaction: input)
            var events: [RemoteTouchInput] = []
            input.onSend = { events.append($0) }
            let points = [CGPoint(x: rect.minX + 25, y: rect.minY + 64),
                          CGPoint(x: rect.minX + 18, y: rect.minY + 84),
                          CGPoint(x: rect.minX + 6, y: rect.minY + 90),
                          CGPoint(x: rect.minX + 40, y: rect.midY)]
            for point in points { pan.tap(at: point, isFinger: true, braking: false) }
            XCTAssertEqual(events.map(\.phase), Array(repeating: .tap, count: points.count))
            for (event, point) in zip(events, points) {
                XCTAssertEqual(event.x, (point.x - rect.minX) / rect.width, accuracy: 0.0001)
                XCTAssertEqual(event.y, (point.y - rect.minY) / rect.height, accuracy: 0.0001)
            }
        }
    }

    func testTapEntranceIsNarrowerThanSwipeEntranceAndUsesOnlyMiddleOfVideo() {
        let size = CGSize(width: 1112, height: 834)
        XCTAssertTrue(DirectTouchEdgeGesture.containsTap(CGPoint(x: 6, y: 417), size: size, aspectRatio: 4.0 / 3))
        XCTAssertFalse(DirectTouchEdgeGesture.containsTap(CGPoint(x: 7, y: 417), size: size, aspectRatio: 4.0 / 3))
        XCTAssertFalse(DirectTouchEdgeGesture.containsTap(CGPoint(x: 3, y: 100), size: size, aspectRatio: 4.0 / 3))
        XCTAssertFalse(DirectTouchEdgeGesture.containsTap(CGPoint(x: 3, y: 700), size: size, aspectRatio: 4.0 / 3))
        XCTAssertTrue(DirectTouchEdgeGesture.contains(CGPoint(x: 16, y: 417), size: size, aspectRatio: 4.0 / 3))
        XCTAssertFalse(DirectTouchEdgeGesture.contains(CGPoint(x: 17, y: 417), size: size, aspectRatio: 4.0 / 3))
        let input = input()
        let pan = DirectTouchFingerPan(interaction: input)
        var events: [RemoteTouchInput] = []
        input.onSend = { events.append($0) }
        pan.begin(at: CGPoint(x: 24, y: 150), translation: CGPoint(x: 30, y: 0))
        pan.end(translation: CGPoint(x: 30, y: 0), velocity: .zero, allowsMomentum: false)
        XCTAssertTrue(events.allSatisfy { $0.phase == .scroll })
        XCTAssertEqual(events.reduce(0) { $0 + ($1.deltaX ?? 0) }, 45)
    }
}
