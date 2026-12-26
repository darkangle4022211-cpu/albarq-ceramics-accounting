# ALBARQ Ceramics Accounting ERP — Architecture & Knowledge Graph Report

- **Generated:** 2026-09-24T18:29:42Z
- **Version:** `1.0.0`
- **Architecture Pattern:** Enterprise Multi-Tier .NET 6 WPF MVVM Architecture with SQLCipher Database
- **Total Nodes:** 12
- **Total Edges:** 12
- **Subsystem Groups:** 5

---

## 1. Executive Summary
Multi-tier enterprise accounting, ceramic tile stock control, wholesale POS, and financial reporting ERP built on .NET 6 WPF MVVM, SQLCipher encrypted SQLite, Flyway migrations (V1-V18), and dual-tier pricing.

---

## 2. Subsystems & Component Communities

### 📦 Subsystem: WPF Presentation (MVVM)
*Views, ViewModels, Ribbon Shell, and Document Center.*

- **`App.xaml.cs`** (`entrypoint`): Application startup, IOC container registration, and splash loader. *(Path: `ALBARQ.Desktop/App.xaml.cs`)*
- **`MainWindow.xaml`** (`main_view`): Master navigation shell, tab manager, and quick-action ribbon. *(Path: `ALBARQ.Desktop/Views/MainWindow.xaml`)*
- **`SalesInvoiceViewModel.cs`** (`view_model`): Sale invoice calculation, carton/meter converter, discount rules. *(Path: `ALBARQ.Desktop/ViewModels/SalesInvoiceViewModel.cs`)*
- **`InventoryViewModel.cs`** (`view_model`): Tile inventory tracking, batch allocation, and weighted cost calculation. *(Path: `ALBARQ.Desktop/ViewModels/InventoryViewModel.cs`)*
- **`DocumentCenterViewModel.cs`** (`view_model`): Document management, scanned receipt and billty attachment viewer. *(Path: `ALBARQ.Desktop/ViewModels/DocumentCenterViewModel.cs`)*

### 📦 Subsystem: ALBARQ.Core Domain Layer
*Ceramic pricing engine, customer ledgers, and invoice models.*

- **`ALBARQ.Core Models`** (`domain_entities`): Customer, Item, SaleInvoice, PurchaseInvoice, and Ledger entities. *(Path: `ALBARQ.Core/Models/`)*
- **`PricingEngine.cs`** (`domain_service`): Calculates multi-tier ceramic wholesale, contractor, and retail prices. *(Path: `ALBARQ.Core/Services/PricingEngine.cs`)*

### 📦 Subsystem: ALBARQ.Data Persistence
*EF Core context, SQLCipher encryption, and V1-V18 schema migrations.*

- **`AlbarqDbContext.cs`** (`data_context`): Entity Framework Core SQLCipher encrypted database context. *(Path: `ALBARQ.Data/AlbarqDbContext.cs`)*
- **`DocumentImageRepository.cs`** (`repository`): BLOB repository for storing scanned receipts and payment proof. *(Path: `ALBARQ.Data/Repositories/DocumentImageRepository.cs`)*
- **`Migrations V1..V18`** (`db_migrations`): Flyway SQL migrations: billty tracking, stock histories, document images. *(Path: `ALBARQ.Data/Migrations/`)*

### 📦 Subsystem: ALBARQ.Reports Engine
*Thermal invoice slips, customer account statements, and PDF reports.*

- **`ReportGenerator.cs`** (`reports`): FastReport and SkiaSharp thermal invoice receipt generator. *(Path: `ALBARQ.Reports/ReportGenerator.cs`)*

### 📦 Subsystem: Packaging & Inno Setup
*Inno Setup compiler installer scripts and portable builds.*

- **`installer.iss`** (`packaging`): Inno Setup compiler script for building self-contained portable .exe. *(Path: `installer.iss`)*

---

## 3. Communication Protocols & Edge Relationships

- **`wpf_app`** ➜ **`main_window`**: Show MainWindow *(Protocol: `WPF Thread`)*
- **`main_window`** ➜ **`sales_vm`**: DataContext = SalesVM *(Protocol: `XAML Binding`)*
- **`main_window`** ➜ **`inventory_vm`**: DataContext = InventoryVM *(Protocol: `XAML Binding`)*
- **`main_window`** ➜ **`doc_center_vm`**: DataContext = DocCenterVM *(Protocol: `XAML Binding`)*
- **`sales_vm`** ➜ **`pricing_engine`**: GetItemPrice() *(Protocol: `Method Call`)*
- **`sales_vm`** ➜ **`core_models`**: New SaleInvoice *(Protocol: `Instantiate`)*
- **`sales_vm`** ➜ **`db_context`**: SaveChangesAsync() *(Protocol: `EF Core`)*
- **`inventory_vm`** ➜ **`db_context`**: Stock Reconciliation *(Protocol: `EF Core`)*
- **`doc_center_vm`** ➜ **`doc_repo`**: SaveDocumentImage() *(Protocol: `Repository Call`)*
- **`db_context`** ➜ **`migrations`**: ExecuteSqlRaw(V1..V18) *(Protocol: `SQL Migration`)*
- **`sales_vm`** ➜ **`report_service`**: PrintThermalSlip() *(Protocol: `SkiaSharp / Windows Spooler`)*
- **`inno_installer`** ➜ **`wpf_app`**: Bundle SingleFile Exe *(Protocol: `Build Pipeline`)*

---

## 4. End-to-End Data & Lifecycle Flows

### 🔄 Ceramics POS Sale Invoice Creation & Inventory Deduction
- 1. Cashier opens Sales Invoice View and selects customer account
- 2. Tile item entered via barcode scanner or SKU search
- 3. PricingEngine checks customer discount tier and applies wholesale rate
- 4. Quantity converted from cartons to square meters automatically
- 5. Invoice committed to SQLCipher database within transaction scope
- 6. Stock balance in items table decreased by sold quantity; history logged
- 7. Thermal receipt sent directly to POS printer via ReportGenerator
