using System.Text.Json;
using ABCRetails.Models;
using ABCRetails.Models.ViewModels;
using ABCRetails.Services;
using Microsoft.AspNetCore.Mvc;

namespace ABCRetails.Controllers
{
    public class OrderController : Controller
    {
        private readonly IAzureStorageService _storageService;

        public OrderController(IAzureStorageService storageService)
        {
            _storageService = storageService;
        }

        public async Task<IActionResult> Index()
        {
            var orders = await _storageService.GetAllEntitiesAsync<Order>();
            return View(orders);
        }

        public async Task<IActionResult> Create()
        {
            var customers = await _storageService.GetAllEntitiesAsync<Customer>();
            var products = await _storageService.GetAllEntitiesAsync<Product>();
            var viewModel = new OrderCreateViewModel
            {
                Customers = customers,
                Products = products
            };
            return View(viewModel);
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Create(OrderCreateViewModel model)
        {
            if (ModelState.IsValid)
            {
                try
                {
                    // Get customer and product details
                    var customer = await _storageService.GetEntityAsync<Customer>("Customer", model.CustomerId);
                    var product = await _storageService.GetEntityAsync<Product>("Product", model.ProductId);

                    if (customer == null || product == null)
                    {
                        ModelState.AddModelError("", "Invalid customer or product selected.");
                        await PopulateDropdowns(model);
                        return View(model);
                    }

                    // Check stock availability
                    if (product.StockAvailable < model.Quantity)
                    {
                        ModelState.AddModelError("Quantity", $"Insufficient stock available: {product.StockAvailable}");
                        await PopulateDropdowns(model);
                        return View(model);
                    }

                    var utcOrderDate = DateTime.SpecifyKind(model.OrderDate, DateTimeKind.Utc);

                    // Create order
                    var order = new Order
                    {
                        CustomerId = model.CustomerId,
                        Username = customer.Username,
                        ProductId = model.ProductId,
                        ProductName = product.ProductName,
                        OrderDate = utcOrderDate,
                        Quantity = model.Quantity,
                        UnitPrice = product.Price,
                        TotalPrice = product.Price * model.Quantity,
                        Status = "Submitted" // Always starts as Submitted
                    };

                    await _storageService.AddEntityAsync(order);

                    // Update product stock
                    product.StockAvailable -= model.Quantity;
                    await _storageService.UpdateEntityAsync(product);

                    // Send queue message for new order
                    var orderMessage = new
                    {
                        OrderId = order.OrderId,
                        CustomerId = order.CustomerId,
                        CustomerName = $"{customer.Name} {customer.Surname}",
                        ProductName = product.ProductName,
                        Quantity = order.Quantity,
                        TotalPrice = order.TotalPrice,
                        OrderDate = order.OrderDate,
                        Status = order.Status
                    };
                    await _storageService.SendMessageAsync("order-notifications", JsonSerializer.Serialize(orderMessage));

                    // Send stock update message
                    var stockMessage = new
                    {
                        ProductId = product.ProductId,
                        ProductName = product.ProductName,
                        PreviousStock = product.StockAvailable + model.Quantity,
                        NewStock = product.StockAvailable,
                        UpdatedBy = "Order System",
                        UpdateDate = DateTime.UtcNow
                    };
                    await _storageService.SendMessageAsync("stock-updates", JsonSerializer.Serialize(stockMessage));

                    TempData["Success"] = $"Order {order.OrderId} submitted successfully!";
                    return RedirectToAction(nameof(Index));
                }
                catch (Exception ex)
                {
                    ModelState.AddModelError(string.Empty, $"Error creating order: {ex.Message}");
                    await PopulateDropdowns(model);
                }
            }
            return View(model);
        }

        private async Task PopulateDropdowns(OrderCreateViewModel model)
        {
            model.Customers = await _storageService.GetAllEntitiesAsync<Customer>();
            model.Products = await _storageService.GetAllEntitiesAsync<Product>();
        }

        // GET: Order/Edit/5
        public async Task<IActionResult> Edit(string id)
        {
            if (string.IsNullOrEmpty(id))
            {
                return NotFound();
            }

            try
            {
                // Corrected to use GetEntityAsync for consistency
                var order = await _storageService.GetEntityAsync<Order>("Order", id);
                if (order == null)
                {
                    return NotFound();
                }

                return View(order);
            }
            catch (Exception ex)
            {
                TempData["Error"] = $"Error loading order: {ex.Message}";
                return RedirectToAction(nameof(Index));
            }
        }

        // POST: Order/Edit/5
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Edit(string id, Order order)
        {
            if (id != order.OrderId)
            {
                return NotFound();
            }

            // Remove ETag validation errors since we're handling it manually
            ModelState.Remove("ETag");
            ModelState.Remove("Timestamp");

            if (ModelState.IsValid)
            {
                try
                {
                    // Get the current order to retrieve the ETag and all current data
                    // Corrected to use GetEntityAsync for consistency
                    var currentOrder = await _storageService.GetEntityAsync<Order>("Order", id);
                    if (currentOrder == null)
                    {
                        TempData["Error"] = "Order not found or may have been modified by another user.";
                        return RedirectToAction(nameof(Index));
                    }

                    // Assign updated values from the form to the fetched entity
                    currentOrder.Status = order.Status;
                    currentOrder.ProductName = order.ProductName;
                    currentOrder.Quantity = order.Quantity;
                    // Add other fields you want to update here

                    // Ensure UTC datetime
                    currentOrder.OrderDate = DateTime.SpecifyKind(currentOrder.OrderDate, DateTimeKind.Utc);

                    // Corrected to use UpdateEntityAsync for consistency
                    await _storageService.UpdateEntityAsync(currentOrder);
                    TempData["Success"] = "Order status updated successfully!";
                    return RedirectToAction(nameof(Index));
                }
                catch (Exception ex)
                {
                    ModelState.AddModelError("", $"Error updating order: {ex.Message}");

                    // Reload the order data if update fails
                    try
                    {
                        // Corrected to use GetEntityAsync for consistency
                        var reloadedOrder = await _storageService.GetEntityAsync<Order>("Order", id);
                        if (reloadedOrder != null)
                        {
                            return View(reloadedOrder);
                        }
                    }
                    catch
                    {
                        // If we can't reload, redirect to index
                        return RedirectToAction(nameof(Index));
                    }
                }
            }
            return View(order);
        }

        public async Task<IActionResult> UpdateOrderStatus(string id, string newStatus)
        {
            try
            {
                var order = await _storageService.GetEntityAsync<Order>("Order", id);
                if (order == null)
                {
                    return NotFound();
                }

                order.Status = newStatus;
                await _storageService.UpdateEntityAsync(order);
                TempData["Success"] = $"Order {order.OrderId} status updated to {newStatus}!";
            }
            catch (Exception ex)
            {
                TempData["Error"] = $"Error updating order status: {ex.Message}";
            }
            return RedirectToAction(nameof(Index));
        }

        [HttpPost]
        public async Task<IActionResult> CancelOrder(string id)
        {
            try
            {
                var order = await _storageService.GetEntityAsync<Order>("Order", id);
                if (order == null)
                {
                    return NotFound();
                }
                // Logic to update stock and cancel the order
                if (order.Status == "Submitted" || order.Status == "Processing")
                {
                    order.Status = "Cancelled";
                    await _storageService.UpdateEntityAsync(order);
                    var product = await _storageService.GetEntityAsync<Product>("Product", order.ProductId);
                    if (product != null)
                    {
                        product.StockAvailable += order.Quantity;
                        await _storageService.UpdateEntityAsync(product);
                    }
                    TempData["Success"] = $"Order {order.OrderId} has been cancelled.";
                }
            }
            catch (Exception ex)
            {
                TempData["Error"] = $"Error cancelling order: {ex.Message}";
            }
            return RedirectToAction(nameof(Index));
        }
    }
}
