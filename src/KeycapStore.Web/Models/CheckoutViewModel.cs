using System.ComponentModel.DataAnnotations;

using KeycapStore.Application.Carts;
using KeycapStore.Application.Orders;
using KeycapStore.Domain.Orders;

using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace KeycapStore.Web.Models;

public sealed class CheckoutViewModel : AddressViewModel
{
    [Display(Name = "Salvar este endereço na minha conta para as próximas compras")]
    public bool SaveAddress { get; set; }

    [Required(ErrorMessage = "Escolha uma opção de frete.")]
    public int? ShippingServiceId { get; set; }

    [StringLength(Coupon.MaxCodeLength, ErrorMessage = "Use no máximo 30 caracteres.")]
    [Display(Name = "Cupom de desconto (opcional)")]
    public string? CouponCode { get; set; }

    [BindNever]
    public Coupon? AppliedCoupon { get; set; }

    public decimal Discount => AppliedCoupon is null ? 0m : Cart.Lines.Sum(l => AppliedCoupon.UnitDiscount(l.UnitPrice) * l.Quantity);

    [BindNever]
    public IReadOnlyList<ShippingOption> ShippingOptions { get; set; } = [];

    [BindNever]
    public CartView Cart { get; set; } = CartView.Empty;
}
