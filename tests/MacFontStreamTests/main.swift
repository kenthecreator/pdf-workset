import Foundation

// Exercise physical order that differs from the object numbers.
func fixture(correct: Bool) -> Data {
    var pdf = "%PDF-1.4\n"
    var positions = [0,0,0,0]
    for id in [3,1,2] {
        positions[id] = pdf.utf8.count
        pdf += "\(id) 0 obj\n"
        if id == 1 { pdf += "<< /Type /Catalog >>\n" }
        else {
            let bytes = "font\nendstream\nendobj\n\(id)"
            let field = correct ? " /Length \(bytes.utf8.count)" : ""
            pdf += "<<\(field) /Subtype /CIDFontType0C >> \nstream\n\(bytes)\nendstream\n"
        }
        pdf += "endobj\n"
    }
    let offset = pdf.utf8.count
    pdf += "xref\n0 4\n0000000000 65535 f \n"
    for pos in positions.dropFirst() { pdf += String(format: "%010d 00000 n \n", pos) }
    pdf += "\ntrailer\n<< /Root 1 0 R /Size 4 >>\nstartxref\n\(offset)\n%%EOF\n"
    return Data(pdf.utf8)
}

let original = fixture(correct: false)
let fixed = fixture(correct: true)
precondition(FontStreamLength.repaired(original) == fixed)
precondition(FontStreamLength.repaired(fixed) == fixed)
let incomplete = Data(original.dropLast(40))
precondition(FontStreamLength.repaired(incomplete) == incomplete)
