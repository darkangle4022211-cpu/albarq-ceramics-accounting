namespace ALBARQ.Core.Enums;

/// <summary>
/// Business unit. The app supports TWO distinct businesses (Ceramics and Water Tanks),
/// each with its own data, branding, and UI flow. The launcher (BusinessSelectorView)
/// picks the active business at startup. There is no "Combined" view by design — clients
/// manage each business separately.
/// </summary>
public enum BusinessUnit
{
    Ceramics = 1,
    WaterTanks = 2
}

/// <summary>
/// Item grade — A-grade is full quality, B-grade is damaged/discounted.
/// Q3: damage flow lets owner choose per-item; Q5: B-grade carries A-grade cost.
/// </summary>
public enum ItemGrade
{
    A = 1,
    B = 2
}

/// <summary>
/// Payment method. Q-unanswered: cheque handling — for v1.0 we record payment method
/// but cheque bounce tracking is a v1.1 feature.
/// </summary>
public enum PaymentMethod
{
    Cash = 1,
    Bank = 2,
    Cheque = 3
}

/// <summary>
/// Customer's payment cycle — drives the Friday recovery list and overdue logic.
/// Q11: status = days since last payment, default 30 days.
/// </summary>
public enum PaymentCycle
{
    Weekly = 1,
    Friday = 2,
    Monthly = 3
}

/// <summary>
/// Khata status — what shows on the customer card.
/// - Paid: balance = 0
/// - Current: balance > 0, not overdue
/// - Overdue: balance > 0, days_since_last_payment > threshold (default 30)
/// - Friday: payment_cycle = Friday AND balance > 0
/// </summary>
public enum KhataStatus
{
    Paid = 0,
    Current = 1,
    Overdue = 2,
    Friday = 3
}

/// <summary>
/// Purchase / sale status.
/// </summary>
public enum DocumentStatus
{
    Draft = 0,
    Posted = 1,
    Voided = 2
}

/// <summary>
/// Expense category. Q2: per-purchase expenses (mazdoori, parali, transport, damaged) feed true cost.
/// Rent, utilities, salaries stay in P&L only (not in true cost) but schema is overhead-ready.
/// </summary>
public enum ExpenseCategory
{
    Mazdoori = 1,
    Parali = 2,
    Transport = 3,
    DamagedGoods = 4,
    Rent = 5,
    Utilities = 6,
    Salaries = 7,
    Other = 99
}

/// <summary>
/// Truck size — affects transport cost allocation.
/// </summary>
public enum TruckSize
{
    Small = 1,
    Medium = 2,
    Large = 3  // Large Mazda
}

/// <summary>
/// Damaged item disposition. Q3: owner decides per item.
/// - WriteOff: damaged item is junk, no stock created, value lost as expense
/// - BGrade: damaged item is sellable at discount, becomes B-grade stock at A-grade cost
/// </summary>
public enum DamageDisposition
{
    WriteOff = 1,
    BGrade = 2
}

/// <summary>
/// Sale type. Q-unanswered: live vs parchi-first — both modes supported via date picker.
/// </summary>
public enum SaleType
{
    Cash = 1,
    Credit = 2  // khata
}

/// <summary>
/// Phase AW: cash ledger entry classification. Direction (Inflow/Outflow) is
/// denormalized as a separate int column on the row so the Balance Sheet can
/// SUM without joining.
/// </summary>
public enum CashEntryType
{
    CustomerPayment = 1,    // Inflow: cash collected from a customer on khata
    CashSale = 2,           // Inflow: cash sale (direct cash, not credit)
    CapitalInjection = 3,   // Inflow: owner put personal cash INTO the business
    OtherInflow = 4,        // Inflow: bank withdrawal, refund received, etc.
    SupplierPayment = 5,    // Outflow: cash paid to a supplier on khata
    CashExpense = 6,        // Outflow: cash paid for an expense (rent, util, salary)
    OwnerDrawing = 7,       // Outflow: owner took cash OUT for personal use
    OtherOutflow = 8        // Outflow: bank deposit, refund paid, etc.
}
