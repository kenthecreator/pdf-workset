import AppKit
import PDFKit
import QuartzCore

let printSettingsHint = "システムの印刷画面で用紙サイズ、片面・両面、長辺とじ・短辺とじ、カラー・白黒、印刷品質を設定します。選べる項目はプリンターによって異なります。"

extension Editor {
    func printSnapshot() throws -> PDFDocument {
        guard let document, document.allowsPrinting else {
            throw NSError(domain: "Printing", code: 1, userInfo: [NSLocalizedDescriptionKey: "このPDFでは印刷が許可されていません。"])
        }
        if document.isEncrypted { return document }
        guard let data = Markup.rendering(currentPages, { document.dataRepresentation() }),
              let copy = PDFDocument(data: FontStreamLength.repaired(data)), copy.pageCount == document.pageCount else {
            throw NSError(domain: "Printing", code: 2, userInfo: [NSLocalizedDescriptionKey: "印刷用のPDFを作成できません。"])
        }
        return copy
    }

    private func preparePrintSnapshot() throws -> PDFDocument {
        guard let content = window.contentView else { return try printSnapshot() }
        // PDFKit snapshots use live annotations on the main thread. Draw before serialization.
        let card = NSVisualEffectView(frame: NSRect(x: content.bounds.midX - 155,
            y: content.bounds.midY - 46, width: 310, height: 92))
        card.material = .popover
        card.blendingMode = .withinWindow
        card.wantsLayer = true
        card.layer?.cornerRadius = 14
        card.layer?.masksToBounds = true
        let label = NSTextField(labelWithString: "印刷用のPDFを準備しています…")
        label.alignment = .center
        label.frame = NSRect(x: 10, y: 48, width: 290, height: 22)
        let bar = NSProgressIndicator(frame: NSRect(x: 30, y: 22, width: 250, height: 14))
        bar.isIndeterminate = true
        bar.usesThreadedAnimation = true
        card.addSubview(label)
        card.addSubview(bar)
        content.addSubview(card)
        bar.startAnimation(nil)
        window.displayIfNeeded()
        CATransaction.flush()
        defer {
            bar.stopAnimation(nil)
            card.removeFromSuperview()
        }
        return try printSnapshot()
    }

    @objc func printPreview() { preparePrint(preview: true) }
    @objc func printPDF() { preparePrint(preview: false) }

    private func preparePrint(preview: Bool) {
        guard window.attachedSheet == nil, window.makeFirstResponder(nil) else { return }
        do {
            let proof = try preparePrintSnapshot()
            if !preview { runPrint(proof); return }
            let panel = PrintPreviewPanel(proof, owner: self)
            window.beginSheet(panel) { [weak self, panel] result in
                panel.orderOut(nil)
                if result == .OK { self?.runPrint(proof) }
                if result == .continue { self?.saveAs() }
            }
        } catch { self.error(error.localizedDescription) }
    }

    private func runPrint(_ proof: PDFDocument) {
        guard let operation = proof.printOperation(for: NSPrintInfo.shared.copy() as? NSPrintInfo,
                                                    scalingMode: .pageScaleToFit, autoRotate: true) else {
            error("印刷画面を開けません。")
            return
        }
        operation.showsPrintPanel = true
        operation.printPanel.options.formUnion([.showsPaperSize, .showsOrientation, .showsScaling,
                                                .showsCopies, .showsPageRange, .showsPreview])
        operation.showsProgressPanel = true
        operation.runModal(for: window, delegate: nil, didRun: nil, contextInfo: nil)
    }
}

final class PrintPreviewPanel: NSPanel {
    let viewer = PDFView()
    let number = NSTextField(labelWithString: "")
    let heading = NSTextField(labelWithString: "")
    let previous = NSButton()
    let next = NSButton()

    init(_ proof: PDFDocument, owner: Editor) {
        let size = owner.window.frame.size
        super.init(contentRect: NSRect(x: 0, y: 0, width: size.width * 0.91, height: size.height * 0.88),
                   styleMask: [.titled, .fullSizeContentView], backing: .buffered, defer: false)
        appearance = owner.window.effectiveAppearance
        titlebarAppearsTransparent = true
        titleVisibility = .hidden
        let root = contentView!
        heading.font = .boldSystemFont(ofSize: 14)
        let save = NSButton(title: "PDFを保存", target: self, action: #selector(exportCopy))
        save.isEnabled = owner.canEdit && !proof.isEncrypted
        let close = NSButton(title: "閉じる", target: self, action: #selector(dismissPanel))
        close.keyEquivalent = "\u{1b}"
        let header = NSStackView(views: [heading, NSView(), save, close])
        header.edgeInsets = NSEdgeInsets(top: 0, left: 16, bottom: 0, right: 12)
        func control(_ title: String, _ action: Selector, _ button: NSButton = NSButton()) -> NSButton {
            button.title = title
            button.target = self
            button.action = action
            button.bezelStyle = .rounded
            return button
        }
        let printButton = control("印刷設定と印刷…", #selector(startPrint))
        printButton.toolTip = printSettingsHint
        let tools = NSStackView(views: [NSView(), control("−", #selector(smaller)),
            control("＋", #selector(larger)), control("全体表示", #selector(fit)),
            control("‹", #selector(backPage), previous), number, control("›", #selector(forwardPage), next),
            NSView(), printButton])
        tools.edgeInsets = NSEdgeInsets(top: 0, left: 12, bottom: 0, right: 12)
        tools.appearance = NSAppearance(named: .darkAqua)
        tools.wantsLayer = true
        tools.layer?.backgroundColor = NSColor(white: 0.22, alpha: 1).cgColor
        viewer.backgroundColor = NSColor(white: 0.14, alpha: 1)
        viewer.displayMode = .singlePage
        for view in [header, tools, viewer] {
            root.addSubview(view)
            view.translatesAutoresizingMaskIntoConstraints = false
            view.leadingAnchor.constraint(equalTo: root.leadingAnchor).isActive = true
            view.trailingAnchor.constraint(equalTo: root.trailingAnchor).isActive = true
        }
        NSLayoutConstraint.activate([
            header.topAnchor.constraint(equalTo: root.topAnchor), header.heightAnchor.constraint(equalToConstant: 50),
            tools.topAnchor.constraint(equalTo: header.bottomAnchor), tools.heightAnchor.constraint(equalToConstant: 42),
            viewer.topAnchor.constraint(equalTo: tools.bottomAnchor), viewer.bottomAnchor.constraint(equalTo: root.bottomAnchor)
        ])
        root.layoutSubtreeIfNeeded()
        viewer.document = proof
        viewer.autoScales = true
        NotificationCenter.default.addObserver(self, selector: #selector(refresh), name: .PDFViewPageChanged, object: viewer)
        refresh()
    }

    @objc func refresh() {
        guard let doc = viewer.document, let page = viewer.currentPage else { return }
        let i = doc.index(for: page)
        previous.isEnabled = i > 0
        next.isEnabled = i + 1 < doc.pageCount
        number.stringValue = "\(i + 1) / \(doc.pageCount)"
        let box = page.bounds(for: .mediaBox)
        let rotated = page.rotation % 180 != 0
        let w = Int(((rotated ? box.height : box.width) * 25.4 / 72).rounded())
        let h = Int(((rotated ? box.width : box.height) * 25.4 / 72).rounded())
        let paper = min(w,h) == 210 && max(w,h) == 297 ? "A4" : "\(w) × \(h) mm"
        heading.stringValue = "印刷プレビュー（\(paper)・\(w > h ? "横向き" : "縦向き")）"
    }
    @objc func backPage() { viewer.goToPreviousPage(nil) }
    @objc func forwardPage() { viewer.goToNextPage(nil) }
    @objc func smaller() { viewer.zoomOut(nil) }
    @objc func larger() { viewer.zoomIn(nil) }
    @objc func fit() { viewer.autoScales = true }
    @objc func dismissPanel() { sheetParent?.endSheet(self, returnCode: .cancel) }
    @objc func exportCopy() { sheetParent?.endSheet(self, returnCode: .continue) }
    @objc func startPrint() { sheetParent?.endSheet(self, returnCode: .OK) }
}
