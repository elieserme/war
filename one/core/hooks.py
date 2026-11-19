"""What a resource adds to the generic CRUD (core.resources); subclass NoHooks"""


class NoHooks:
    def validate(self, tx, caller, record, existing):
        """Before a create (existing None) or an update, in the transaction; refuse with a Problem"""

    def check(self, record, errs):
        """Rules of the body the fields cannot say, checked with them before the permission"""

    def after_create(self, tx, record):
        """In the transaction, right after a record is created or restored"""

    def before_delete(self, tx, record):
        pass

    def after_write(self):
        """After any committed write"""

    def present(self, caller, record, view: dict):
        """On every record answered: the URLs of its images, what the caller may not see"""

    def preload(self, caller, records):
        """Reads for a whole page what present needs (one query, not one per record)"""

    def owner(self, caller) -> list[str] | None:
        """The fields of the users a record belongs to, when the caller sees only theirs"""
        return None

    def filter(self, origin, queryset, tenant):
        """Conditions of the list from parameters the generic filters do not know (Spec.extra)"""
        return queryset

    def load(self, records):
        """The values of the virtual fields of the records read"""

    def prepare(self, tx, record, instance):
        """Before the row of a new record is saved"""

    def store(self, tx, record, existing):
        """The virtual fields of the record written (existing None on a create)"""

    def after_delete(self, tx, record):
        """In the transaction, right after the record is deleted"""
