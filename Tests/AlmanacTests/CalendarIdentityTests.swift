import XCTest

/// Calendar identity across accounts: same-named calendars are told apart by id, never guessed.
final class CalendarIdentityTests: XCTestCase {
    private let icloudWork = CalendarInfo(id: "ic-work", title: "Work", colorHex: "#111111", sourceID: "src-icloud", sourceTitle: "iCloud", writable: true)
    private let exchangeWork = CalendarInfo(id: "ex-work", title: "Work", colorHex: "#222222", sourceID: "src-ex", sourceTitle: "Exchange", writable: true)
    private let sharedWork = CalendarInfo(id: "ex-shared", title: "Work", colorHex: "#333333", sourceID: "src-ex2", sourceTitle: "Exchange", writable: false)
    private let projects = CalendarInfo(id: "ic-proj", title: "Work Projects", colorHex: "#444444", sourceID: "src-icloud", sourceTitle: "iCloud", writable: true)
    private let holidays = CalendarInfo(id: "sub-hol", title: "US Holidays", colorHex: "#555555", sourceID: "src-sub", sourceTitle: "Subscribed", writable: false)
    private let personal = CalendarInfo(id: "ic-personal", title: "Personal", colorHex: "#666666", sourceID: "src-icloud", sourceTitle: "iCloud", writable: true)

    private var all: [CalendarInfo] { [icloudWork, exchangeWork, sharedWork, projects, holidays, personal] }

    func testNothingAskedIsNone() {
        XCTAssertEqual(CalendarIdentity.resolve(id: nil, title: nil, in: all), .none)
        XCTAssertEqual(CalendarIdentity.resolve(id: "", title: "  ", in: all), .none)
    }

    func testSameNameInTwoAccountsIsAmbiguousNotFirst() {
        guard case let .ambiguous(hits) = CalendarIdentity.resolve(id: nil, title: "Work", in: all) else {
            return XCTFail("a shared name must not pick a calendar")
        }
        XCTAssertEqual(hits.map(\.id), ["ic-work", "ex-work", "ex-shared"])
        XCTAssertEqual(CalendarIdentity.resolve(id: nil, title: "work", in: all), .ambiguous(hits))
    }

    func testDuplicateAccountNamesAreToldApartById() {
        // Two Exchange accounts, each with a "Work" calendar: only the id says which.
        XCTAssertEqual(CalendarIdentity.resolve(id: "ex-work", title: nil, in: all), .found(exchangeWork))
        XCTAssertEqual(CalendarIdentity.resolve(id: "ex-shared", title: nil, in: all), .found(sharedWork))
        XCTAssertEqual(CalendarIdentity.resolve(id: "ic-work", title: "Work", in: all), .found(icloudWork))
    }

    func testIdIsExactAndNeverFallsBackToTheName() {
        XCTAssertEqual(CalendarIdentity.resolve(id: "gone", title: nil, in: all), .unknown)
        XCTAssertEqual(CalendarIdentity.resolve(id: "gone", title: "Personal", in: all), .unknown)
        XCTAssertEqual(CalendarIdentity.resolve(id: "EX-WORK", title: nil, in: all), .unknown)
    }

    func testIdWithAnotherCalendarsNameIsAMismatch() {
        XCTAssertEqual(CalendarIdentity.resolve(id: "ic-personal", title: "Work", in: all), .mismatch(personal))
        XCTAssertEqual(CalendarIdentity.resolve(id: "ic-personal", title: "personal", in: all), .found(personal))
    }

    func testWholeNameBeatsPrefixAndPrefixMustBeUnique() {
        let one = [icloudWork, projects]
        XCTAssertEqual(CalendarIdentity.resolve(id: nil, title: "Work", in: one), .found(icloudWork))
        XCTAssertEqual(CalendarIdentity.resolve(id: nil, title: "work p", in: one), .found(projects))
        XCTAssertEqual(CalendarIdentity.resolve(id: nil, title: "Wo", in: one), .ambiguous([icloudWork, projects]))
        XCTAssertEqual(CalendarIdentity.resolve(id: nil, title: "holi", in: all), .found(holidays))
        XCTAssertEqual(CalendarIdentity.resolve(id: nil, title: "Nope", in: all), .unknown)
    }

    func testReadOnlyCalendarIsReportedAsItIs() {
        // The caller refuses writes to it; resolution never swaps in a writable namesake.
        guard case let .found(c) = CalendarIdentity.resolve(id: "sub-hol", title: nil, in: all) else { return XCTFail() }
        XCTAssertFalse(c.writable)
        guard case let .found(h) = CalendarIdentity.resolve(id: nil, title: "US Holidays", in: all) else { return XCTFail() }
        XCTAssertEqual(h.id, "sub-hol")
        XCTAssertFalse(h.writable)
        // A writable and a read-only calendar with the same name: still ambiguous.
        XCTAssertEqual(CalendarIdentity.resolve(id: nil, title: "Work", in: [exchangeWork, sharedWork]), .ambiguous([exchangeWork, sharedWork]))
    }

    func testTemplateStableKeyCanBeSharedByTwoAccountsWithTheSameName() {
        XCTAssertEqual(exchangeWork.stableKey, sharedWork.stableKey)
        XCTAssertEqual(CalendarIdentity.resolve(stableKey: "Exchange/Work", in: all), .ambiguous([exchangeWork, sharedWork]))
        XCTAssertEqual(CalendarIdentity.resolve(stableKey: "iCloud/Work", in: all), .found(icloudWork))
        XCTAssertEqual(CalendarIdentity.resolve(stableKey: "Google/Work", in: all), .unknown)
    }

    func testAmbiguityMessageNamesEveryCandidateWithAccountAndId() {
        let m = CalendarIdentity.ambiguityMessage("Work", [icloudWork, sharedWork])
        XCTAssertTrue(m.contains("Work (iCloud) calendarId ic-work"), m)
        XCTAssertTrue(m.contains("Work (Exchange) calendarId ex-shared, read-only"), m)
        XCTAssertTrue(m.contains("Pass calendarId"), m)
    }
}
