"""Rich notebook output with a dependency-free headless execution path."""
from pathlib import Path
import base64
import pandas as pd

CAPTURE = None


def show_table(value, digits=6):
    if not isinstance(value, pd.DataFrame):
        value = pd.DataFrame(value)
    if CAPTURE is not None:
        CAPTURE.append({'output_type': 'display_data', 'metadata': {},
                        'data': {'text/plain': [value.to_string(index=False)],
                                 'text/html': [value.to_html(index=False, border=0,
                                                            float_format=lambda x: f'{x:.{digits}g}')]}})
    else:
        from IPython.display import display
        display(value)


def show_figure(path):
    path = Path(path)
    if CAPTURE is not None:
        CAPTURE.append({'output_type': 'display_data', 'metadata': {},
                        'data': {'image/png': base64.b64encode(path.read_bytes()).decode('ascii'),
                                 'text/plain': [path.name]}})
    else:
        from IPython.display import Image, display
        display(Image(filename=str(path)))
