import UIKit
import XCTest
import YingchuiProtocol
@testable import YingchuiPad

@MainActor
final class LandscapeTouchTests: XCTestCase {
    func testNewTouchAfterUnrecognizedTapReplacesOldOrigin() throws {
        var origin = DirectTouchPanOrigin()
        origin.begin(at: CGPoint(x: 988, y: 440))
        // 上一个点按没有使 pan 进入 began/ended，新触点仍须重新起算。
        origin.begin(at: CGPoint(x: 1, y: 462))
        XCTAssertEqual(origin.translation(to: CGPoint(x: 30, y: 464.5)), CGPoint(x: 29, y: 2.5))
        let input = DirectTouchInteraction()
        input.size = CGSize(width: 1112, height: 834)
        input.aspectRatio = 4.0 / 3
        var events: [RemoteTouchInput] = []
        input.onSend = { events.append($0) }
        DirectTouchFingerPan(interaction: input).begin(at: try XCTUnwrap(origin.start),
            translation: try XCTUnwrap(origin.translation(to: CGPoint(x: 30, y: 464.5))))
        XCTAssertEqual(events.map(\.phase), [.hover])
        XCTAssertEqual(events.last?.x, 0)
    }

    func testFirstContactRemainsEdgeOriginAfterRecognitionThreshold() throws {
        var origin = DirectTouchPanOrigin()
        origin.receive(at: CGPoint(x: 14, y: 417))
        origin.receive(at: CGPoint(x: 70, y: 417))
        XCTAssertEqual(origin.start, CGPoint(x: 14, y: 417))
        let movement = try XCTUnwrap(origin.translation(to: CGPoint(x: 70, y: 417)))
        XCTAssertEqual(movement, CGPoint(x: 56, y: 0))
        let input = DirectTouchInteraction()
        input.size = CGSize(width: 1112, height: 834)
        input.aspectRatio = 4.0 / 3
        var events: [RemoteTouchInput] = []
        input.onSend = { events.append($0) }
        DirectTouchFingerPan(interaction: input).begin(at: try XCTUnwrap(origin.start), translation: movement)
        XCTAssertEqual(events.map(\.phase), [.hover])
        XCTAssertEqual(events.last?.x, 0)
    }

    func testOriginClearsAcrossRotationAndRejectsInvalidCoordinates() {
        var origin = DirectTouchPanOrigin()
        origin.receive(at: CGPoint(x: 20, y: 417))
        origin.clear()
        XCTAssertNil(origin.translation(to: CGPoint(x: 30, y: 417)))
        origin.receive(at: CGPoint(x: CGFloat.nan, y: 200))
        XCTAssertNil(origin.start)
        origin.receive(at: CGPoint(x: 20, y: 556))
        XCTAssertEqual(origin.translation(to: CGPoint(x: 60, y: 556)), CGPoint(x: 40, y: 0))
    }

    func testLandscapeAndPortraitUseTheirCurrentVideoContentBounds() {
        for size in [CGSize(width: 1112, height: 834), CGSize(width: 834, height: 1112)] {
            let input = DirectTouchInteraction()
            input.size = size
            input.aspectRatio = 4.0 / 3
            var events: [RemoteTouchInput] = []
            input.onSend = { events.append($0) }
            let pan = DirectTouchFingerPan(interaction: input)
            pan.begin(at: CGPoint(x: 12, y: size.height / 2), translation: CGPoint(x: 28, y: 2))
            XCTAssertEqual(events.map(\.phase), [.hover])
            XCTAssertEqual(events.last?.x, 0)
            XCTAssertEqual(events.last?.y, 0.5)
        }
    }

    func testHorizontalScrollAndMomentumIgnoreMinorVerticalJitter() {
        let session = DirectTouchScrollSession()
        var events: [(CGPoint, RemoteScrollPhase)] = []
        session.onSend = { _, delta, phase in events.append((delta, phase)) }
        session.begin(at: .zero)
        session.move(by: CGPoint(x: 12, y: 2))
        session.move(by: CGPoint(x: 10, y: -1))
        session.end(velocity: CGPoint(x: 1000, y: 80), allowsMomentum: true, now: 10)
        session.tick(now: 10.02)
        XCTAssertTrue(events.allSatisfy { $0.0.y == 0 })
        XCTAssertTrue(events.contains { $0.1.isMomentum && $0.0.x > 0 })
        session.cancel()
    }

    func testIntentionalDiagonalScrollingKeepsBothAxes() {
        let session = DirectTouchScrollSession()
        var changed: [CGPoint] = []
        session.onSend = { _, delta, phase in if phase == .began || phase == .changed { changed.append(delta) } }
        session.begin(at: .zero)
        session.move(by: CGPoint(x: 10, y: 10))
        session.end()
        XCTAssertEqual(changed, [CGPoint(x: 15, y: 15)])
    }

    func testHorizontalDirectionCanReverseWithoutLeakingVerticalRemainder() {
        let session = DirectTouchScrollSession()
        var changed: [CGPoint] = []
        session.onSend = { _, delta, phase in if phase == .began || phase == .changed { changed.append(delta) } }
        session.begin(at: .zero)
        session.move(by: CGPoint(x: 12, y: 1))
        session.move(by: CGPoint(x: -24, y: 1))
        session.end()
        XCTAssertEqual(changed.map(\.x), [18, -36])
        XCTAssertEqual(changed.map(\.y), [0, 0])
    }

    func testCarouselStartsWithDirectionalMovementAndMomentumStartsWithMovement() {
        let session = DirectTouchScrollSession()
        var events: [(CGPoint, RemoteScrollPhase)] = []
        session.onSend = { _, delta, phase in events.append((delta, phase)) }
        session.begin(at: .zero)
        XCTAssertTrue(events.isEmpty)
        session.move(by: CGPoint(x: -20, y: 1))
        XCTAssertEqual(events.first?.1, .began)
        XCTAssertEqual(events.first?.0, CGPoint(x: -30, y: 0))
        session.end(velocity: CGPoint(x: -1000, y: 1), allowsMomentum: true, now: 10)
        XCTAssertEqual(events.last?.1, .ended)
        session.tick(now: 10.02)
        XCTAssertEqual(events.last?.1, .momentumBegan)
        XCTAssertLessThan(events.last?.0.x ?? 0, 0)
        session.cancel()
    }

    func testEmptyGestureDoesNotSendSpuriousBeginOrMomentum() {
        let session = DirectTouchScrollSession()
        var phases: [RemoteScrollPhase] = []
        session.onSend = { _, _, phase in phases.append(phase) }
        session.begin(at: .zero)
        session.end(velocity: CGPoint(x: 1000, y: 0), allowsMomentum: true, now: 10)
        XCTAssertTrue(phases.isEmpty)
        XCTAssertFalse(session.isActive)
    }
}
