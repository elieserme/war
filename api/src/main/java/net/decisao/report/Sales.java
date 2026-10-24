package net.decisao.report;

import java.util.HashMap;
import java.util.Map;
import java.util.UUID;

import net.decisao.auth.User;
import net.decisao.custom.CustomWhere;

// What the sales reports share: the period of the completed sales and who sees them (04 §12.2)
final class Sales {

    static final String VIEW_ALL = "sales.view_all";

    private Sales() {
    }

    // Completed in the period, in the store; without sales.view_all, only the user's own sales
    static CustomWhere where(Report.Context context) {
        return new CustomWhere()
                .and("o.completedAt >= :start", "start", context.start())
                .and("o.completedAt < :end", "end", context.end())
                .and("o.storeId = :store", "store", context.uuid("storeId"))
                .and("o.sellerId = :seller", "seller", context.can(VIEW_ALL) ? null : context.userId());
    }

    static String userName(Report.Context context, Object id) {
        User user = context.em().find(User.class, (UUID) id);
        return user == null ? id.toString() : user.name;
    }

    // The names of the users by id, looked up once each
    static final class Names {

        private final Report.Context context;
        private final Map<UUID, String> names = new HashMap<>();

        Names(Report.Context context) {
            this.context = context;
        }

        String of(UUID id) {
            return id == null ? null : names.computeIfAbsent(id, each -> userName(context, each));
        }
    }
}
