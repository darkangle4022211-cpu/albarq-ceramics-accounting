# AL-BARQ Desktop — Product Brief
## Business Management System for AL-BARQ Ceramics & Sanitary

**Version:** 1.0.0  
**Date:** June 2026  
**Prepared by:** Y-Coding  
**Status:** Ready for Development  

---

## 1. Product Vision

### 1.1 Elevator Pitch
AL-BARQ Desktop is a single-user, offline-first business management application for AL-BARQ Ceramics & Sanitary, a Pakistani wholesale ceramics and sanitary fixtures dealer. It replaces handwritten ledgers, manual stock tracking, and calculator-based profit calculations with a digital double-entry accounting system, AI-assisted insights, and automated reporting — all while keeping the owner's financial data strictly on his own computer.

### 1.2 Problem Statement

**Current Pain Points (As-Is):**
- Owner maintains multiple handwritten ledgers (khata/udhaar) for credit customers — prone to errors, hard to search, easy to lose
- Stock tracking is manual — no real-time visibility into A-grade vs B-grade inventory
- Purchase bills are recorded by hand — no automatic cost calculation including transport, labor, and packaging
- True cost per item is calculated mentally or on calculator — slow and error-prone
- Expenses (mazdoori, parali, transport) are scattered across notebooks — hard to trace per purchase
- No automated reports — owner spends hours calculating daily/weekly/monthly profits manually
- No demand forecasting — stockouts or overstocking happen frequently
- Credit recovery relies on memory — no automated Friday collection reminders
- Business data is at risk — no backup system, single point of failure

**Impact:**
- Lost revenue from uncollected credit (khata)
- Wrong pricing decisions due to inaccurate cost calculations
- Stockouts of fast-moving items, dead stock of slow items
- Hours wasted on manual bookkeeping instead of business growth
- No data-driven insights for profit maximization

### 1.3 Solution Statement

**AL-BARQ Desktop (To-Be):**
- **Digital Khata Ledger:** Automatic credit tracking, overdue alerts, Friday recovery lists, customer statements
- **Smart Inventory:** A/B grade separation, low-stock alerts, automatic stock updates on every sale/purchase
- **True Cost Engine:** Automatic weighted cost calculation including proportional expense distribution (mazdoori, parali, transport, damaged goods)
- **AI-Powered Insights:** Profit suggestions, demand forecasting, expense anomaly detection, customer insights, natural language search, auto-categorization
- **OCR Bill Scanner:** Scan printed/handwritten purchase bills via camera, webcam, or flatbed scanner — auto-extract data
- **Instant Reports:** Daily, weekly, monthly P&L with one click — PDF, Excel, or direct print
- **Auto-Backup:** Encrypted daily backups to local folder + USB drive detection
- **Privacy-First:** Zero financial data leaves the device without explicit owner consent

### 1.4 Target User

**Primary User:** AL-BARQ Ceramics & Sanitary Shop Owner (single user, no staff login)
- **Demographics:** Male, 35-55, Pakistani wholesale dealer
- **Tech Comfort:** Basic computer literacy, uses WhatsApp, familiar with mobile apps
- **Language:** Bilingual — English for business/formal, Roman Urdu for daily operations
- **Work Environment:** Shop counter PC, 8+ hours/day usage, brightly lit shop
- **Hardware:** Windows 10/11 PC, potentially 5-10 years old (4GB RAM, Core i3)
- **Internet:** Intermittent or metered — core features must work offline

### 1.5 Business Goals

| Goal | Metric | Target |
|------|--------|--------|
| Reduce bookkeeping time | Hours per day on manual ledgers | From 3 hours → 30 minutes |
| Improve credit recovery | Uncollected khata balance | Reduce by 40% in 6 months |
| Eliminate stockouts | Stockout incidents per month | From 10+ → 2 or fewer |
| Increase profit margin | Average profit per item | Increase by 15% via true-cost pricing |
| Reduce data loss risk | Backup frequency | From never → daily automatic |
| Faster decision making | Time to generate monthly report | From 4 hours → 2 minutes |

---

## 2. Market & Competitive Analysis

### 2.1 Competitive Landscape

| Competitor | Type | Strengths | Weaknesses | AL-BARQ Advantage |
|------------|------|-----------|------------|-------------------|
| **Manual Ledgers** | Paper-based | Zero cost, familiar | Error-prone, slow, no backup | Digital, searchable, automatic calculations |
| **Excel Spreadsheets** | Generic software | Flexible, widely known | No inventory linking, no AI, fragile formulas | Purpose-built, integrated, AI-powered |
| **QuickBooks** | International accounting | Comprehensive, cloud | English-only, expensive, cloud-only, not for Pakistani wholesale | Localized (Roman Urdu), offline-first, true-cost engine, khata-focused |
| **Hisab-AI (Mobile)** | Existing mobile app | Familiar to owner | Mobile-only, small screen, no printer support | Desktop-optimized, faster data entry, direct print, scanner support |
| **Local Pakistani Software** | Generic POS | Cheap, local support | Poor UI, no AI, no true-cost calc, no privacy | Modern UI, AI features, weighted cost, privacy-first |

### 2.2 Unique Selling Propositions (USPs)

1. **True Cost Engine:** The only system that automatically distributes expenses (mazdoori, parali, transport, damaged goods) proportionally across items by value — a PKR-5,000 item absorbs more cost than a PKR-200 item
2. **A/B Grade Stock Management:** Separate inventory pools for premium and discounted stock with independent pricing
3. **Friday Recovery Cycle:** Built-in Pakistani wholesale credit collection workflow — automatic Friday due lists
4. **AI-Powered Business Intelligence:** Natural language queries, demand forecasting, profit suggestions — all on the free Groq tier
5. **Privacy-First Architecture:** Core accounting works 100% offline. AI is opt-in per session. Data never syncs to cloud without consent
6. **OCR Bill Scanner:** Supports camera, webcam, flatbed scanner, and PDF — Tesseract offline + Groq Vision smart parse
7. **Dual Business Units:** Ceramics and Water Tanks run as separate businesses with combined P&L view

---

## 3. Product Requirements

### 3.1 Functional Requirements

#### 3.1.1 Purchase Management (Khareedari)
- **FR-PUR-001:** Record every purchase bill with: bill number, date, supplier, item name, color, grade (A/B), quantity, unit, purchase rate, total
- **FR-PUR-002:** Auto-generate sequential purchase bill serial numbers (P-000001, P-000002, etc.)
- **FR-PUR-003:** Add transport details per bill — truck size (Small / Medium / Large Mazda), truck number, driver
- **FR-PUR-004:** Record damaged items separately per purchase — item name, rate, quantity, value lost, reason
- **FR-PUR-005:** Attach expenses to each purchase bill: mazdoori (labor), parali (packaging), transport, damaged goods
- **FR-PUR-006:** Calculate weighted true cost per item automatically: ((Old Stock × Old Cost) + (New Stock × New True Cost)) / (Old Stock + New Stock)
- **FR-PUR-007:** Distribute expenses proportionally by item value — bigger items absorb more cost
- **FR-PUR-008:** OCR import — scan printed or handwritten bills via camera, webcam, flatbed scanner, or PDF upload
- **FR-PUR-009:** OCR confidence indicators — green (>90%), yellow (70-90%), red (<70%)
- **FR-PUR-010:** AI smart parse via Groq Vision — auto-extract structured data from scanned bills
- **FR-PUR-011:** Save scanned bill image alongside purchase record for future reference

#### 3.1.2 Items & Stock Management (Samaan aur Stock)
- **FR-INV-001:** Maintain master list of all items with: name, SKU, category, color, grade (A/B), unit, cost price, sale price, markup %, stock quantity, reorder level
- **FR-INV-002:** Product categories: Ceramics, Plastic Items, Geysers, Shower Sets (Plastic), Shower Sets (Steel), Commode Covers
- **FR-INV-003:** Auto-update stock on every purchase (increase) and sale (decrease)
- **FR-INV-004:** Separate stock pools for A-grade and B-grade items
- **FR-INV-005:** Low-stock alerts when quantity ≤ reorder level
- **FR-INV-006:** Stock transfer between A↔B grades with reason tracking
- **FR-INV-007:** Stock history — full incoming/outgoing log per item with running balance
- **FR-INV-008:** Price history — graph of cost price changes over time (weighted average)

#### 3.1.3 Expense Management (Kharcha)
- **FR-EXP-001:** Record expenses per purchase bill: mazdoori, parali, transport, damaged goods
- **FR-EXP-002:** Standalone expense entry: date, category, amount, description, truck link, recurring flag
- **FR-EXP-003:** Expense categories: Mazdoori, Parali, Transport, Damaged Goods, Rent, Utilities, Other
- **FR-EXP-004:** Recurring expenses — frequency (Daily, Weekly, Monthly), end date
- **FR-EXP-005:** Expense register with filters by category, date range, truck
- **FR-EXP-006:** Monthly expense trend chart by category
- **FR-EXP-007:** Total expense summary per purchase bill (for true cost calculation)

#### 3.1.4 True Cost & Sale Rate (Asli Qeemat aur Sale Rate)
- **FR-CST-001:** Auto-calculate true cost per item after purchase + expenses are entered
- **FR-CST-002:** Expense distribution formula: Item Share = (Item Value / Total Item Value) × Total Expenses
- **FR-CST-003:** True cost per unit = Purchase Rate + (Item Expense Share / Quantity)
- **FR-CST-004:** Owner sets sale rate or markup % per item — system produces final sale rate list
- **FR-CST-005:** Display true cost as reference during sale entry (read-only, for pricing guidance)
- **FR-CST-006:** Profit per item = Sale Rate - True Cost (visible in reports)

#### 3.1.5 Sales Management (Bikri)
- **FR-SAL-001:** Quick sale entry — pick item, enter quantity, system shows current cost, owner enters sale rate
- **FR-SAL-002:** Two sale types: cash sale (naqad) and credit sale (khata/udhaar)
- **FR-SAL-003:** A-grade and B-grade items sold from separate stock pools with different prices
- **FR-SAL-004:** Auto-calculate total, discount, tax (if FBR mode), amount paid, balance due
- **FR-SAL-005:** Auto-generate sequential sales bill numbers (S-000001, S-000002, etc.)
- **FR-SAL-006:** Payment methods: Cash, Bank Transfer, Cheque
- **FR-SAL-007:** Credit sale auto-updates customer khata balance
- **FR-SAL-008:** Cash sale with partial payment auto-converts to credit
- **FR-SAL-009:** Stock validation — warn if insufficient stock, allow override with confirmation
- **FR-SAL-010:** Credit limit validation — warn if sale exceeds customer's credit limit
- **FR-SAL-011:** Save & Print invoice in one action
- **FR-SAL-012:** Return / credit note support (v1.1)

#### 3.1.6 Customers & Khata (Udhaar)
- **FR-KHA-001:** Customer master: name, phone, address, NTN, credit limit, payment cycle (Weekly/Friday/Monthly)
- **FR-KHA-002:** Record credit sales against customer — balance auto-increases
- **FR-KHA-003:** Record recoveries/payments received — balance auto-decreases
- **FR-KHA-004:** Friday recovery cycle — automatic list of customers due for collection on Friday
- **FR-KHA-005:** Outstanding balance per customer, real-time
- **FR-KHA-006:** Customer ledger — full transaction history with running balance
- **FR-KHA-007:** Customer statement — printable PDF/Excel
- **FR-KHA-008:** Status badges: Paid (green), Current (blue), Overdue (red), Friday (amber)
- **FR-KHA-009:** Search and filter by name, phone, status
- **FR-KHA-010:** Soft delete customer only if balance = 0

#### 3.1.7 Water Tanks (Pani ke Tanks — Separate Business)
- **FR-TNK-001:** Separate business unit toggle: Ceramics | Water Tanks | Combined View
- **FR-TNK-002:** Independent purchasing, stock, sales, and accounting for Water Tanks
- **FR-TNK-003:** Separate P&L for Water Tanks vs Ceramics
- **FR-TNK-004:** Combined view showing overall business performance
- **FR-TNK-005:** Shared customers list (optional) or separate (configurable)
- **FR-TNK-006:** Color-coded UI: red for Ceramics, blue for Water Tanks

#### 3.1.8 Reports (Hisaab-Kitab)
- **FR-RPT-001:** Daily summary: sales, purchases, expenses, net profit for any single day
- **FR-RPT-002:** Weekly P&L: profit/loss by category, top products, customer summary
- **FR-RPT-003:** Monthly statement: full P&L, balance sheet summary, cash flow
- **FR-RPT-004:** Customer statement: all transactions for one customer, date range filter
- **FR-RPT-005:** Stock valuation: current stock value at cost and sale price, by grade
- **FR-RPT-006:** Expense breakdown: pie chart + table by category, date range
- **FR-RPT-007:** A/R aging: khata balances grouped by overdue periods
- **FR-RPT-008:** Profit per item: true cost vs sale rate, margin % per item
- **FR-RPT-009:** Export formats: on-screen, PDF (QuestPDF), Excel (ClosedXML), direct print
- **FR-RPT-010:** Print preview before actual print
- **FR-RPT-011:** FBR-compliant invoice format with NTN (when FBR mode enabled)

#### 3.1.9 AI Features (Zeheen Madad)
- **FR-AI-001:** Smart Profit Suggestions — AI analyzes past sales and recommends best sale rate per item
- **FR-AI-002:** Demand Forecasting — predicts which items will run out based on historical sales
- **FR-AI-003:** Expense Anomaly Alerts — flags unusual spikes (e.g., 3x normal transport cost)
- **FR-AI-004:** Customer Insights — identifies top customers, flags long-overdue khata
- **FR-AI-005:** Natural Language Search — owner types questions in English or Roman Urdu, gets instant answers
- **FR-AI-006:** Auto-categorization — suggests product category based on item name during entry
- **FR-AI-007:** AI chat interface with conversation history
- **FR-AI-008:** Opt-in per session — explicit consent before any data sent to Groq
- **FR-AI-009:** Read-only AI — cannot modify data, only query aggregated views
- **FR-AI-010:** SQL validation — block all non-SELECT queries from AI-generated code
- **FR-AI-011:** Rate limiting — max 10 queries/minute, 500K tokens/day (Groq free tier)
- **FR-AI-012:** Fallback to local Tesseract OCR when internet unavailable

#### 3.1.10 OCR Scanner (Bill Scanner)
- **FR-OCR-001:** Input sources: file upload (JPG/PNG/PDF), webcam capture, TWAIN flatbed scanner, drag-and-drop
- **FR-OCR-002:** Local OCR via Tesseract — instant, offline, English + Urdu script
- **FR-OCR-003:** Smart OCR via Groq Vision (Llama 4 Scout) — AI-powered structured extraction
- **FR-OCR-004:** Extract: supplier name, bill date, bill number, items (name, qty, unit, rate), grand total
- **FR-OCR-005:** Confidence scoring per field: high (>90%), medium (70-90%), low (<70%)
- **FR-OCR-006:** Editable preview — owner reviews and corrects before saving
- **FR-OCR-007:** Save scanned image alongside purchase record
- **FR-OCR-008:** Graceful degradation — if Groq fails, fall back to Tesseract raw text

#### 3.1.11 Backup & Security (Mehfooz Rahna)
- **FR-SEC-001:** Core accounting works 100% offline — no internet required
- **FR-SEC-002:** Database encrypted at rest via SQLCipher (open-source, AES-256)
- **FR-SEC-003:** Auto-backup to local folder daily at 23:00 + on app close
- **FR-SEC-004:** USB auto-detect — when drive labeled "ALBARQ-BKP" is inserted, copy latest backup
- **FR-SEC-005:** Backup format: .abk file (ZIP-compressed encrypted SQLite + manifest)
- **FR-SEC-006:** Encryption key: PBKDF2(owner passphrase + Windows DPAPI entropy)
- **FR-SEC-007:** Retention: 30 daily + 12 monthly backups, auto-prune older
- **FR-SEC-008:** Restore: validate integrity, preview record counts, safety backup current data first
- **FR-SEC-009:** Audit log: tracks all INSERT/UPDATE/DELETE with old/new values (JSON)
- **FR-SEC-010:** API key encrypted via Windows DPAPI
- **FR-SEC-011:** No cloud sync without explicit opt-in
- **FR-SEC-012:** Single-user, no login — privacy enforced by physical PC access

#### 3.1.12 Branding & Identity
- **FR-BRN-001:** App opens with AL-BARQ logo and name (البارق سرامکس)
- **FR-BRN-002:** Colors: AL-BARQ red (#C8102E), royal blue (#1E3A8A), white, emerald accents
- **FR-BRN-003:** Software name: AL-BARQ Business Management System (3-5 name options to be proposed)
- **FR-BRN-004:** Multi-language toggle: English ⇄ Roman Urdu, instant switch, no restart
- **FR-BRN-005:** FBR mode toggle: standard invoices vs FBR-compliant with NTN
- **FR-BRN-006:** Sequential invoice numbering with no gaps, voided invoices marked VOID

### 3.2 Non-Functional Requirements

#### 3.2.1 Performance
- **NFR-PER-001:** Cold start < 3 seconds on Core i3 / 4GB RAM
- **NFR-PER-002:** Screen navigation < 100ms click-to-render
- **NFR-PER-003:** Search/filter < 50ms on 10,000 records
- **NFR-PER-004:** Report generation < 2 seconds for 1 year of data
- **NFR-PER-005:** PDF export < 3 seconds for 50-page report
- **NFR-PER-006:** Backup < 5 seconds for 100MB database
- **NFR-PER-007:** AI response < 10 seconds (Groq chat)

#### 3.2.2 Reliability
- **NFR-REL-001:** SQLite WAL mode for atomic transactions — power loss recovery automatic
- **NFR-REL-002:** Single instance enforcement — named mutex, second launch brings first window forward
- **NFR-REL-003:** Graceful degradation — AI features disabled when offline, core features always work
- **NFR-REL-004:** Error logging to local file — no crash data sent to cloud
- **NFR-REL-005:** Database validation on startup — auto-repair if corruption detected

#### 3.2.3 Security
- **NFR-SEC-001:** Database encrypted at rest (SQLCipher AES-256)
- **NFR-SEC-002:** API keys encrypted via Windows DPAPI (user-specific, machine-bound)
- **NFR-SEC-003:** No hardcoded credentials — all sensitive data in encrypted storage
- **NFR-SEC-004:** Audit log for all data modifications — tamper-evident
- **NFR-SEC-005:** Backup files encrypted — unreadable even if USB drive lost

#### 3.2.4 Usability
- **NFR-USE-001:** Keyboard-navigable all forms — full Tab order, Enter to submit, Esc to cancel
- **NFR-USE-002:** Keyboard shortcuts: F2 (first product), F9 (Save & Print), Ctrl+N (add row), Esc (cancel)
- **NFR-USE-003:** Screen reader compatible — AutomationProperties.Name on all controls
- **NFR-USE-004:** High contrast support — respects Windows high-contrast theme
- **NFR-USE-005:** Font scaling — readable at 125% and 150% Windows DPI
- **NFR-USE-006:** Color + icon redundancy — never rely on color alone for status

#### 3.2.5 Compatibility
- **NFR-COM-001:** Windows 10/11 primary target (64-bit)
- **NFR-COM-002:** Single self-contained .exe — no runtime dependencies
- **NFR-COM-003:** USB-installable — copy .exe, install, run
- **NFR-COM-004:** Minimum resolution: 1366×768 (support 1920×1080 optimally)
- **NFR-COM-005:** Touch screen optional support (for tablet PCs)

#### 3.2.6 Maintainability
- **NFR-MNT-001:** MVVM architecture — testable, maintainable, separation of concerns
- **NFR-MNT-002:** Modular project structure — Core, Data, Services, AI, Reports, Desktop layers
- **NFR-MNT-003:** Resource files (.resx) for localization — English and Roman Urdu strings
- **NFR-MNT-004:** Semantic versioning — MAJOR.MINOR.PATCH
- **NFR-MNT-005:** Auto-update check — silent version check on startup, manual install

---

## 4. User Stories

### 4.1 Purchase Entry (Daily Core Task)

**Story 1: Manual Purchase Entry**
> As an owner, I want to record a new purchase bill manually so that my stock and costs are updated immediately.

**Acceptance Criteria:**
- Given I am on the New Purchase screen
- When I enter supplier name, bill reference, date, truck, and item details (name, color, grade, qty, rate)
- And I add expenses (mazdoori, parali, transport, damaged goods)
- And I click Save
- Then the system calculates true cost per item, updates stock, generates bill number P-XXXXXX, and shows success toast

**Story 2: OCR Purchase Entry**
> As an owner, I want to scan a supplier bill using my webcam or scanner so that I don't have to type everything manually.

**Acceptance Criteria:**
- Given I am on the New Purchase screen
- When I click Upload File / Webcam / Scanner
- And the image is captured
- Then Tesseract extracts text instantly (offline)
- And I can click "Smart Parse" to send to Groq Vision
- And AI returns structured data with confidence scores
- And I review and correct fields
- And I click Save
- Then the purchase is recorded with scanned image attached

### 4.2 Sale Entry (Daily Core Task)

**Story 3: Cash Sale**
> As an owner, I want to record a cash sale quickly so that I can serve customers without delay.

**Acceptance Criteria:**
- Given I am on the New Sale screen
- When I select "Cash Sale" customer
- And I add items, quantities, and enter sale rates
- And I enter amount paid = total
- And I click Save & Print
- Then the system reduces stock, generates bill S-XXXXXX, and prints invoice

**Story 4: Credit Sale (Khata)**
> As an owner, I want to record a credit sale so that the customer's balance is updated automatically.

**Acceptance Criteria:**
- Given I am on the New Sale screen
- When I select a customer from dropdown
- And I add items, quantities, and sale rates
- And I leave amount paid = 0 (or partial)
- And I click Save
- Then the system reduces stock, generates bill S-XXXXXX, updates customer balance, and shows "Balance Due: Rs. X"

### 4.3 Khata Management (Weekly Core Task)

**Story 5: Friday Recovery**
> As an owner, I want to see a list of all customers who owe money this Friday so that I can collect before Jummah.

**Acceptance Criteria:**
- Given it is Friday morning
- When I open the Khata screen
- And I click "Friday Recovery" filter
- Then I see a list of customers with payment cycle = Friday and balance > 0
- And I can print the collection list
- And I can record payments as I collect

**Story 6: Customer Statement**
> As an owner, I want to print a customer's full transaction history so that I can show them during settlement.

**Acceptance Criteria:**
- Given I am on a customer's detail page
- When I click "Print Statement"
- Then a PDF is generated with all transactions, running balance, and totals
- And I can also export to Excel

### 4.4 Inventory Management (Daily Monitoring)

**Story 7: Low Stock Alert**
> As an owner, I want to be warned when an item is running low so that I can reorder before stockout.

**Acceptance Criteria:**
- Given an item's stock quantity ≤ reorder level
- When I open the Dashboard or Stock screen
- Then the item appears in "Low Stock Items" with amber warning
- And I can click to create a purchase order (v1.1)

**Story 8: Stock Transfer A→B**
> As an owner, I want to transfer items from A-grade to B-grade stock so that I can sell damaged goods at discount.

**Acceptance Criteria:**
- Given I am on the Stock Transfer screen
- When I select product, from-grade A, to-grade B, quantity, and reason
- And I click Transfer
- Then A-grade stock decreases, B-grade stock increases
- And a journal entry is auto-created
- And audit log records the transfer

### 4.5 AI Assistance (As-Needed)

**Story 9: Profit Suggestion**
> As an owner, I want to ask AI "How can I increase my profit?" so that I get data-driven recommendations.

**Acceptance Criteria:**
- Given AI is enabled and I have 3+ months of data
- When I type "How can I increase my profit?" in AI chat
- Then AI analyzes margins, slow stock, and customer patterns
- And returns specific suggestions: "Raise sale rate of Item X by 10% — it has 80% margin and sells fast"

**Story 10: Natural Language Search**
> As an owner, I want to ask "What were my total sales last Friday?" so that I get instant answers without navigating reports.

**Acceptance Criteria:**
- Given AI is enabled
- When I type "What were my total sales last Friday?"
- Then AI generates a safe SELECT query
- And executes it on local SQLite
- And returns the answer in Roman Urdu or English
- And the query is logged for audit

### 4.6 Backup & Recovery (Critical Safety)

**Story 11: Daily Auto-Backup**
> As an owner, I want my data backed up automatically every night so that I never lose my records.

**Acceptance Criteria:**
- Given auto-backup is enabled
- When the clock reaches 23:00
- Then the system creates an encrypted .abk file in the configured folder
- And if USB drive "ALBARQ-BKP" is inserted, it copies the backup there
- And I see a green checkmark in the top bar next day

**Story 12: Restore from Backup**
> As an owner, I want to restore my data from a backup file so that I can recover after a PC crash.

**Acceptance Criteria:**
- Given I have a .abk backup file
- When I go to Settings → Backup & Restore → Restore
- And I select the .abk file
- Then the system validates integrity and shows preview (date, record counts)
- And warns "This will replace current data"
- And creates a safety backup of current state
- And restores the data
- And restarts the app

---

## 5. Technical Architecture

### 5.1 Tech Stack

| Layer | Technology | Justification |
|-------|-----------|---------------|
| **Framework** | .NET 6 WPF | Native performance, smallest RAM footprint, single-file publish, Windows 10/11 |
| **UI Pattern** | MVVM (CommunityToolkit.Mvvm) | Testable, maintainable, industry standard |
| **Database** | SQLite + SQLitePCLRaw.bundle_e_sqlcipher | Zero-config, encrypted at rest, open-source free |
| **ORM** | Dapper | Fast, lightweight, raw SQL for complex reports |
| **PDF** | QuestPDF | Free MIT license, C# native, no iText headaches |
| **Excel** | ClosedXML | Free MIT license, clean .xlsx |
| **OCR Local** | Tesseract (TesseractOCR NuGet) | 100% offline, English + Urdu |
| **OCR Smart** | Groq Vision API (Llama 4 Scout) | AI-powered parsing, 500K free tokens/day |
| **AI Chat** | Groq API (Llama 3.3 70B) | Fast inference, free tier sufficient |
| **HTTP** | HttpClient + Polly | Resilient with exponential backoff |
| **DI** | Microsoft.Extensions.DependencyInjection | Standard .NET IoC |
| **Logging** | Serilog + file sink | Structured, local-only, rotated |
| **Installer** | Inno Setup | Single .exe, silent install, Start Menu shortcut |

### 5.2 System Architecture

```
┌─────────────────────────────────────────┐
│           ALBARQ.Desktop (WPF)          │
│  ┌─────────┐ ┌─────────┐ ┌──────────┐  │
│  │  Views  │ │Controls │ │Resources │  │
│  │ (XAML)  │ │(Custom) │ │(.resx)   │  │
│  └────┬────┘ └────┬────┘ └────┬─────┘  │
│       │           │           │        │
│  ┌────┴───────────┴───────────┴─────┐  │
│  │         ViewModels (MVVM)          │  │
│  └─────────────────┬─────────────────┘  │
│                    │                    │
│  ┌─────────────────┴─────────────────┐  │
│  │         ALBARQ.Services           │  │
│  │  (Business Logic, Calculations)   │  │
│  └─────────────────┬─────────────────┘  │
│                    │                    │
│  ┌────────┐  ┌────┴────┐  ┌──────────┐  │
│  │ALBARQ. │  │ALBARQ.  │  │ALBARQ.   │  │
│  │Data    │  │AI       │  │Reports   │  │
│  │(SQLite)│  │(Groq)   │  │(PDF/Excel)│  │
│  └────────┘  └─────────┘  └──────────┘  │
└─────────────────────────────────────────┘
```

### 5.3 Data Flow

```
User Action (Sale/Purchase/Expense)
    ↓
ViewModel Validation
    ↓
Service Layer Business Rules
    ↓
Dapper Repository (SQL)
    ↓
SQLite + SQLCipher (Encrypted)
    ↓
Auto-Update Stock / Khata / Accounts
    ↓
Audit Log Entry (JSON old/new values)
    ↓
Trigger Backup (if scheduled)
    ↓
Update Dashboard (live bindings)
```

### 5.4 AI/OCR Pipeline

```
User Uploads Image (File/Webcam/Scanner/PDF)
    ↓
Pre-processing (deskew, contrast, binarize)
    ↓
Tesseract OCR (instant, offline)
    ↓
Display Raw Text + Confidence Scores
    ↓
User Clicks "Smart Parse" (optional)
    ↓
Groq Vision API (Llama 4 Scout)
    ↓
Structured JSON: supplier, items, qty, rate, total
    ↓
Map to Purchase Form Fields
    ↓
User Reviews & Corrects
    ↓
Save to Database
```

---

## 6. Go-to-Market Strategy

### 6.1 Pricing Model

| Component | Model | Notes |
|-----------|-------|-------|
| **Software License** | One-time purchase | Custom-built for AL-BARQ, not SaaS |
| **Development Cost** | Fixed project fee | 9-week timeline, Y-Coding delivery |
| **AI Costs** | Free (Groq tier) | 500K tokens/day sufficient for single shop |
| **Maintenance** | Annual retainer | 20% of dev cost for updates/support |
| **Future Add-ons** | Per-feature | Multi-user, mobile companion, POS printer |

### 6.2 Rollout Plan

| Phase | Duration | Deliverable | Owner Action |
|-------|----------|-------------|------------|
| **Design Approval** | Week 0 | Stitch mockups + Figma final | Review screens, approve colors |
| **Phase 1: Foundation** | Weeks 1-2 | Installer, DB, navigation, settings | Test on shop PC |
| **Phase 2: Core Accounting** | Weeks 3-5 | Sales, purchases, khata, stock, expenses | Daily use, feedback |
| **Phase 3: Intelligence** | Weeks 6-7 | Reports, OCR, AI chat | Train on OCR, test AI |
| **Phase 4: Polish** | Week 8 | FBR invoices, scanner, backup, localization | Final approval |
| **Phase 5: Stabilization** | Week 9 | Bug fixes, performance tuning, manual | Sign-off |
| **Go-Live** | Week 10 | Production install on shop PC | Start using daily |

### 6.3 Success Metrics (Post-Launch)

| Metric | Baseline (Manual) | Target (3 Months) | Measurement |
|--------|-------------------|---------------------|-------------|
| Daily bookkeeping time | 3 hours | 30 minutes | Owner self-report |
| Uncollected khata | Rs. 500,000+ | Rs. 300,000 | Khata report |
| Stockout incidents | 10/month | 2/month | Low stock alert log |
| Report generation time | 4 hours | 2 minutes | Timer test |
| Backup compliance | 0% | 100% | Backup log check |
| AI usage | N/A | 5 queries/day | AI conversation log |

---

## 7. Risk Analysis

| Risk | Probability | Impact | Mitigation |
|------|-------------|--------|------------|
| **Groq free tier changes** | Medium | High | Build Tesseract-only fallback; budget for paid tier if needed |
| **Client PC too old for .NET 6** | Low | High | Test on minimum spec early (Phase 1); fallback to .NET Framework 4.8 |
| **TWAIN scanner compatibility** | Medium | Medium | Test with 3+ scanner brands; provide webcam fallback |
| **Roman Urdu translation gaps** | Medium | Medium | Owner reviews all .resx strings before launch; allow English fallback |
| **FBR regulations change** | Low | High | Design FBR mode as toggle; easy to add QR/real-time API in v1.1 |
| **Data corruption on power loss** | Low | Critical | SQLite WAL mode; auto-backup every night; restore tested in Phase 5 |
| **Owner resistance to digital** | Medium | High | Stitch mockups for early buy-in; Roman Urdu UI; 1-page cheat sheet |
| **Scope creep (multi-user, cloud)** | High | Medium | Strict v1.0 scope; document v1.1 roadmap; charge separately |

---

## 8. Future Roadmap

### v1.1 (3 months post-launch)
- Multi-user roles (Owner + Staff + Accountant)
- WhatsApp integration (share invoices, payment reminders)
- Thermal POS printer support (pending printer model confirmation)
- Barcode/QR scanning via USB scanner
- Mobile companion app (Android) for on-the-go sales entry
- FBR real-time API integration (if mandated)

### v1.2 (6 months post-launch)
- Advanced AI: local fine-tuned model for offline AI
- Supplier management (full supplier ledger, not just free text)
- Purchase order generation from low-stock alerts
- Multi-location support (if owner opens second shop)
- Cloud backup option (encrypted, opt-in only)

### v2.0 (12 months post-launch)
- White-label version for other Pakistani wholesalers
- Multi-currency support (PKR, USD for imports)
- Integration with Pakistani banking APIs (payment reconciliation)
- Advanced analytics dashboard (trends, seasonality, cohort analysis)

---

## 9. Appendix

### 9.1 Glossary

| Term | Roman Urdu | Definition |
|------|------------|------------|
| **Khata** | کھاتہ | Customer credit ledger |
| **Udhaar** | ادھار | Credit sale |
| **Parchi** | پرچی | Informal bill/receipt |
| **Mazdoori** | مزدوری | Labor cost |
| **Parali** | پرالی | Packing material cost |
| **Asli Qeemat** | اصلی قیمت | True cost (purchase + distributed expenses) |
| **Bikri Qeemat** | بیچنے کی قیمت | Sale rate / selling price |
| **Khareedari** | خریداری | Purchase |
| **Bikri** | بیچری | Sale |
| **Hisaab-Kitab** | حساب کتاب | Accounting / bookkeeping |
| **Mazda** | مزدا | Truck / transport vehicle |
| **Naqad** | نقد | Cash |
| **Baqi** | باقی | Outstanding / remaining |
| **Jummah** | جمعہ | Friday (credit collection day) |
| **Mehfooz** | محفوظ | Save / secure |
| **Tamam** | تمام | All / everything |
| **Sifar** | صفر | Zero |
| **Zeheen** | ذہین | Intelligent / smart |

### 9.2 Decision Log

| # | Decision | Choice | Rationale | Date |
|---|----------|--------|-----------|------|
| 1 | Tech Stack | .NET 6 WPF | Native speed, single-file publish, Win 10/11 | June 2026 |
| 2 | Database Encryption | SQLitePCLRaw.bundle_e_sqlcipher | Open-source, free, no license cost | June 2026 |
| 3 | AI Provider | Groq API | Free 500K tokens/day, fast inference | June 2026 |
| 4 | OCR | Tesseract + Groq Vision | Offline fallback + smart parse | June 2026 |
| 5 | Users | Owner only, no login | Privacy requirement, simplicity | June 2026 |
| 6 | Language | EN ⇄ Roman Urdu toggle | Bilingual owner, low engineering cost | June 2026 |
| 7 | Visual | Brand-aligned light (red/blue/white) | Logo match, shop lighting suitable | June 2026 |
| 8 | Business Units | Toggle: Ceramics / Tanks / Combined | Clean separation per requirements | June 2026 |
| 9 | Reports | PDF + Excel + Print | Universal business formats | June 2026 |
| 10 | Tax | FBR format with NTN only | Client request, no real-time API | June 2026 |
| 11 | Backup | Auto local + USB detect | Privacy-compliant, disaster-proof | June 2026 |
| 12 | Migration | Start fresh | No mobile data import needed | June 2026 |
| 13 | Printer | A4 default, thermal POS v1.1 | Client printer unknown | June 2026 |
| 14 | Design Tool | Google Stitch → Figma | Visual mockups before code | June 2026 |

### 9.3 Document References

| Document | Purpose | Location |
|----------|---------|----------|
| **design.md** | Technical design, database schema, screen specs | [design.md](sandbox:///mnt/agents/output/design.md) |
| **Stitch Prompt Pack** | 15 ready-to-copy prompts for Google Stitch | [Stitch_Prompt_Pack.md](sandbox:///mnt/agents/output/Stitch_Prompt_Pack.md) |
| **AL-BARQ_Requirements_for_Client_Review.pdf** | Original client requirements | Uploaded |
| **سرامک (1).png** | AL-BARQ logo (pending color extraction) | Uploaded |

---

**Document Owner:** Y-Coding  
**Prepared for:** AL-BARQ Ceramics & Sanitary  
**Review Cycle:** Weekly during development  
**Next Review:** After Phase 1 (Foundation) completion
