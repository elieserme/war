using Decisao.Api.Common.Validation;
using Decisao.Api.Features.SalesOrders;
using FastEndpoints;
using FluentValidation;

namespace Decisao.Api.Features.ServiceOrders;

public sealed class ServiceOrderValidator : Validator<ServiceOrderRequest>
{
    public ServiceOrderValidator()
    {
        RuleFor(r => r.Priority).Required().Pattern("low|normal|high|urgent");
        RuleFor(r => r.CustomerId).Required();
        RuleFor(r => r.ContactName).MaxLength(255);
        RuleFor(r => r.ContactPhone).MaxLength(20);
        RuleFor(r => r.StoreId).Required();
        RuleFor(r => r.ServiceLocation).Required().Pattern("in_store|on_site|remote");
        RuleFor(r => r.ReportedIssue).NotBlank().MaxLength(5000);
        RuleFor(r => r.Diagnosis).MaxLength(5000);
        RuleFor(r => r.Solution).MaxLength(5000);
        RuleFor(r => r.InternalNotes).MaxLength(5000);
        RuleFor(r => r.CustomerNotes).MaxLength(5000);
        RuleFor(r => r.WarrantyDays).AtLeast(0).AtMost(3650);
        RuleFor(r => r.DiscountAmount).Required().DecimalMin("0", true).Digits(13, 2);
        RuleFor(r => r.OtherAmount).Required().DecimalMin("0", true).Digits(13, 2);
        RuleFor(r => r.Equipments).Must(l => l is null || l.Count <= 50).WithMessage("tamanho deve ser entre 0 e 50");
        RuleForEach(r => r.Equipments).SetValidator(new EquipmentValidator());
        RuleFor(r => r.Answers).Must(l => l is null || l.Count <= 100).WithMessage("tamanho deve ser entre 0 e 100");
        RuleForEach(r => r.Answers).ChildRules(a =>
        {
            a.RuleFor(x => x.QuestionId).Required();
            a.RuleFor(x => x.Answer).MaxLength(2000);
        });
        RuleFor(r => r.Items).Must(l => l is null || l.Count <= 500).WithMessage("tamanho deve ser entre 0 e 500");
        RuleForEach(r => r.Items).SetValidator(new ServiceItemValidator());
    }
}

public sealed class EquipmentValidator : AbstractValidator<EquipmentRequest>
{
    public EquipmentValidator()
    {
        RuleFor(x => x.EquipmentType).NotBlank().MaxLength(100);
        RuleFor(x => x.Brand).MaxLength(100);
        RuleFor(x => x.Model).MaxLength(100);
        RuleFor(x => x.SerialNumber).MaxLength(100);
        RuleFor(x => x.Imei).MaxLength(20);
        RuleFor(x => x.Accessories).MaxLength(1000);
        RuleFor(x => x.Condition).MaxLength(1000);
        RuleFor(x => x.PasswordHint).MaxLength(255);
        RuleFor(x => x.Notes).MaxLength(5000);
    }
}

public sealed class ServiceItemValidator : AbstractValidator<ServiceItemRequest>
{
    public ServiceItemValidator()
    {
        RuleFor(x => x.ProductId).Required();
        RuleFor(x => x.Description).MaxLength(255);
        RuleFor(x => x.Quantity).Required().DecimalMin("0", false).Digits(11, 4);
        RuleFor(x => x.UnitPrice).DecimalMin("0", true).Digits(13, 2);
        RuleFor(x => x.DiscountAmount).DecimalMin("0", true).Digits(13, 2);
    }
}

public sealed class ItemsBodyValidator : Validator<ItemsBody>
{
    public ItemsBodyValidator()
    {
        RuleFor(r => r.Items).Required().Must(l => l is null || l.Count <= 500).WithMessage("tamanho deve ser entre 0 e 500");
        RuleForEach(r => r.Items).SetValidator(new ServiceItemValidator());
    }
}

public sealed class EquipmentsBodyValidator : Validator<EquipmentsBody>
{
    public EquipmentsBodyValidator()
    {
        RuleFor(r => r.Equipments).Required().Must(l => l is null || l.Count <= 50).WithMessage("tamanho deve ser entre 0 e 50");
        RuleForEach(r => r.Equipments).SetValidator(new EquipmentValidator());
    }
}

public sealed class AssignValidator : Validator<AssignBody>
{
    public AssignValidator()
    {
        RuleFor(r => r.TechnicianId).Required();
    }
}

public sealed class StatusValidator : Validator<StatusBody>
{
    public StatusValidator()
    {
        RuleFor(r => r.Status).Required().Pattern("diagnosing|awaiting_approval|in_progress|awaiting_parts|cancelled");
        RuleFor(r => r.Notes).MaxLength(1000);
    }
}

public sealed class ApprovalValidator : Validator<ApprovalBody>
{
    public ApprovalValidator()
    {
        RuleFor(r => r.Approved).Required();
        RuleFor(r => r.ApprovedByName).MaxLength(255);
        RuleFor(r => r.Channel).Pattern("presencial|whatsapp|telefone|email");
    }
}

public sealed class CompleteBodyValidator : Validator<CompleteBody>
{
    public CompleteBodyValidator()
    {
        RuleFor(r => r.Diagnosis).MaxLength(5000);
        RuleFor(r => r.Solution).MaxLength(5000);
        RuleFor(r => r.WarrantyDays).AtLeast(0).AtMost(3650);
    }
}

public sealed class DeliverValidator : Validator<DeliverBody>
{
    public DeliverValidator()
    {
        RuleFor(r => r.Payments).Must(l => l is null || l.Count <= 20).WithMessage("tamanho deve ser entre 0 e 20");
        RuleForEach(r => r.Payments).SetValidator(new SalesPaymentValidator());
    }
}
