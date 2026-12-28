from odoo import models

from .validation import EXTENSIONS

PRODUCT_FILE_MODELS = {'product.template', 'product.product', 'mrp.production', 'mrp.workorder'}
TECHNICAL_FIELDS = {
    'x_pronom_technical_' + kind: extensions
    for kind, extensions in EXTENSIONS.items()
    if kind != 'jpg'
}
ATTACHMENT_MODELS = PRODUCT_FILE_MODELS | {'product.document', 'pronom.copilot.publication'}
ATTACHMENT_EXTENSIONS = tuple(extension for extensions in EXTENSIONS.values() for extension in extensions)


class IrBinary(models.AbstractModel):
    _inherit = 'ir.binary'

    def _get_stream_from(
        self, record, field_name='raw', filename=None, filename_field='name',
        mimetype=None, default_mimetype='application/octet-stream',
    ):
        stream = super()._get_stream_from(record, field_name, filename, filename_field, mimetype, default_mimetype)
        if stream.type not in ('data', 'path'):
            return stream

        if record._name in PRODUCT_FILE_MODELS and field_name in TECHNICAL_FIELDS:
            extensions = TECHNICAL_FIELDS[field_name]
            technical_filename_field = field_name + '_filename'
            original_name = filename or (
                self._get_filename_from_record(record, technical_filename_field)
                if technical_filename_field in record else False
            )
        elif (
            record._name == 'ir.attachment' and field_name in ('raw', 'db_datas')
            and record.res_model in ATTACHMENT_MODELS
        ):
            extensions = ATTACHMENT_EXTENSIONS
            original_name = filename or record.name
        else:
            return stream

        # Core can append a MIME-derived or duplicate suffix to a named CAD file.
        # Keep the validated extension, including its original letter case.
        if original_name and original_name.lower().endswith(extensions):
            stream.download_name = original_name.replace('\n', '_').replace('\r', '_')
        return stream
