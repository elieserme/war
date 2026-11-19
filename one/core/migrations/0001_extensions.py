from django.contrib.postgres.operations import UnaccentExtension
from django.db import migrations


class Migration(migrations.Migration):
    """unaccent, for ?q= (the search ignores accents)"""

    dependencies = []
    operations = [UnaccentExtension()]
