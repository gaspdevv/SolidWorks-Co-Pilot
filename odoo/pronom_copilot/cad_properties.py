import unicodedata


PRODUCT_CARD_FIELDS = {
    'x_pronom_cad_revision': ('Revizyon', 'Revision', 'CP_Revision'),
    'x_pronom_cad_material': ('Malzeme', 'Material', 'CP_Material'),
    'x_pronom_cad_manufacturer': ('Üretici', 'Manufacturer', 'CP_Manufacturer'),
    'x_pronom_cad_catalog_code': ('Katalog Kodu', 'Üretici / Katalog Kodu', 'CatalogCode', 'CP_CatalogCode'),
    'x_pronom_cad_unit': ('Birim', 'Unit', 'CP_Unit'),
    'x_pronom_cad_project': ('Proje', 'Proje Adı', 'Project', 'CP_Project'),
    'x_pronom_cad_project_code': ('Proje No', 'Proje Kodu', 'ProjectCode', 'CP_ProjectCode'),
    'x_pronom_cad_document_number': ('Numara', 'Belge No', 'Belge Numarası', 'Doküman No', 'Doküman Numarası',
                                     'DocumentNumber', 'CP_DocumentNumber'),
    'x_pronom_cad_designer': ('Tasarımcı', 'Çizen', 'Designer', 'CP_Designer'),
    'x_pronom_cad_checked_by': ('Kontrol Eden', 'Kontrol', 'CheckedBy', 'CP_CheckedBy'),
    'x_pronom_cad_approved_by': ('Onaylayan', 'Onay', 'ApprovedBy', 'CP_ApprovedBy'),
}
DESCRIPTION_NAMES = ('Açıklama', 'Description', 'CP_Description')
BOOLEAN_CARD_FIELDS = {
    'sale_ok': ('Satılabilir', 'Sellable', 'CP_Sellable'),
    'purchase_ok': ('Satın Alınabilir', 'Purchasable', 'CP_Purchasable'),
}
BOOLEAN_VALUES = {'evet': True, 'yes': True, 'true': True, '1': True,
                  'hayir': False, 'no': False, 'false': False, '0': False}


def _property_key(name):
    normalized = unicodedata.normalize('NFKC', name).casefold()
    return ' '.join(normalized.replace('\u0307', '').replace('ı', 'i').split())


def validate_cad_properties(snapshot):
    if not isinstance(snapshot, dict) or set(snapshot) - {'publication_roles'} != {'active_configuration', 'rows'}:
        raise ValueError('SolidWorks özel özellik paketi geçersiz.')
    active, rows = snapshot['active_configuration'], snapshot['rows']
    if not isinstance(active, str) or len(active) > 512 or '\x00' in active:
        raise ValueError('SolidWorks etkin konfigürasyon adı geçersiz.')
    if not isinstance(rows, list) or len(rows) > 20000:
        raise ValueError('SolidWorks özel özellik listesi geçersiz veya çok büyük.')
    seen = set()
    total_size = 0
    for row in rows:
        if not isinstance(row, dict) or set(row) != {'configuration', 'name', 'expression', 'value'}:
            raise ValueError('SolidWorks özel özellik satırı geçersiz.')
        for key, limit in (('configuration', 512), ('name', 512), ('expression', 65536), ('value', 65536)):
            value = row[key]
            if not isinstance(value, str) or len(value) > limit or '\x00' in value:
                raise ValueError('SolidWorks özel özellik metni geçersiz veya çok uzun.')
            total_size += len(value)
        identity = (row['configuration'], row['name'])
        if not row['name'].strip() or identity in seen or total_size > 2_000_000:
            raise ValueError('SolidWorks özel özellik listesi geçersiz, yinelenmiş veya çok büyük.')
        seen.add(identity)
    if 'publication_roles' in snapshot:
        roles = snapshot['publication_roles']
        if not isinstance(roles, dict) or set(roles) != {'checked_by', 'approved_by'}:
            raise ValueError('Yayın sorumluları geçersiz.')
        if any(not isinstance(value, str) or len(value) > 256 or '\x00' in value for value in roles.values()):
            raise ValueError('Yayın sorumlusu adı geçersiz veya çok uzun.')
    return snapshot


def mapped_cad_properties(snapshot, publisher_name=None):
    scopes = {name: {} for name in ('', snapshot['active_configuration'])}
    for row in snapshot['rows']:
        values = scopes.get(row['configuration'])
        value = row['value'].strip()
        if values is not None and value:
            values.setdefault(_property_key(row['name']), value)

    def value_for(names):
        for scope in (snapshot['active_configuration'], ''):
            for name in names:
                value = scopes[scope].get(_property_key(name))
                if value:
                    return value
        return ''

    mapped = {field: value for field, names in PRODUCT_CARD_FIELDS.items() if (value := value_for(names))}
    for field, names in BOOLEAN_CARD_FIELDS.items():
        value = _property_key(value_for(names))
        if value in BOOLEAN_VALUES:
            mapped[field] = BOOLEAN_VALUES[value]
    if 'publication_roles' in snapshot:
        roles = snapshot['publication_roles']
        mapped.update({
            'x_pronom_cad_designer': publisher_name,
            'x_pronom_cad_checked_by': roles['checked_by'].strip() or False,
            'x_pronom_cad_approved_by': roles['approved_by'].strip() or False,
        })
    return mapped, value_for(DESCRIPTION_NAMES)
