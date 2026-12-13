import Foundation

// PDFKit can omit /Length on uncompressed CFF subsets in stamp appearances.
// Only handle Quartz's single classic xref table and exact object framing.
// Never search for an end marker inside binary font bytes.
enum FontStreamLength {
    private static let header = Data("<< /Subtype /CIDFontType0C >> \nstream\n".utf8)
    private static let footer = Data("\nendstream\nendobj\n".utf8)

    static func repaired(_ pdf: Data) -> Data {
        guard pdf.startIndex == 0, pdf.range(of: header) != nil,
              let marker = pdf.range(of: Data("\nstartxref\n".utf8), options: .backwards),
              let end = pdf[marker.upperBound...].firstIndex(of: 10),
              let xref = Int(String(decoding: pdf[marker.upperBound..<end], as: UTF8.self)),
              xref >= 0, xref < marker.lowerBound,
              pdf[xref...].starts(with: "xref\n0 ".utf8),
              let line = pdf[(xref + 7)...].firstIndex(of: 10),
              let count = Int(String(decoding: pdf[(xref + 7)..<line], as: UTF8.self)),
              count > 0, count <= (marker.lowerBound - line - 1) / 20 else { return pdf }
        let trailer = line + 1 + 20 * count
        let tail = pdf[trailer..<marker.lowerBound]
        guard tail.drop(while: { $0 == 10 || $0 == 13 }).starts(with: "trailer\n".utf8), tail.range(of: Data("/Prev".utf8)) == nil,
              tail.range(of: Data("/XRefStm".utf8)) == nil else { return pdf }

        var objects: [(offset: Int, entry: Int, id: Int)] = []
        for id in 0..<count {
            let entry = line + 1 + id * 20
            if pdf[entry + 17] == 102 { continue } // free
            guard pdf[(entry + 10)..<(entry + 20)].elementsEqual(" 00000 n \n".utf8),
                  let offset = Int(String(decoding: pdf[entry..<(entry + 10)], as: UTF8.self)),
                  offset >= 0, offset < xref,
                  pdf[offset...].starts(with: "\(id) 0 obj\n".utf8) else { return pdf }
            objects.append((offset, entry, id))
        }
        objects.sort { $0.offset < $1.offset }
        var result = Data()
        var cursor = 0
        var shift = 0
        var table = Data(pdf[xref..<marker.upperBound])
        for (i, object) in objects.enumerated() {
            let next = i + 1 < objects.count ? objects[i + 1].offset : xref
            let start = object.offset + "\(object.id) 0 obj\n".utf8.count
            guard start <= next else { return pdf }
            if shift > 0 {
                let pos = object.entry - xref
                let address = String(format: "%010lld", Int64(object.offset + shift))
                guard address.utf8.count == 10 else { return pdf }
                table.replaceSubrange(pos..<(pos + 10), with: address.utf8)
            }
            guard pdf[start..<next].starts(with: header) else { continue }
            let length = next - start - header.count - footer.count
            guard length > 0, pdf[(next - footer.count)..<next] == footer else { return pdf }
            let field = " /Length \(length)"
            let insert = start + "<<".utf8.count
            result.append(pdf[cursor..<insert])
            result.append(contentsOf: field.utf8)
            cursor = insert
            shift += field.utf8.count
        }
        guard shift > 0 else { return pdf }
        result.append(pdf[cursor..<xref])
        result.append(table)
        result.append(contentsOf: String(xref + shift).utf8)
        result.append(pdf[end...])
        return result
    }
}
