from core.resources import routes
from registers import catalog, partners, products, specs

urlpatterns = [
    *routes("stores", specs.STORE),
    *routes("units", specs.UNIT),
    *routes("brands", specs.BRAND),
    *routes("colors", specs.COLOR),
    *routes("warehouses", specs.WAREHOUSE),
    *catalog.urls(),
    *partners.urls(),
    *products.urls(),
]
