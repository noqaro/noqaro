(comment) @comment
[
  (string_literal)
  (system_lib_string)
  (char_literal)
] @string
(number_literal) @number
(primitive_type) @type.builtin
(type_identifier) @type
(field_identifier) @property

(function_declarator declarator: (identifier) @function)
(call_expression function: (identifier) @function)
(preproc_include) @keyword
(preproc_def name: (identifier) @constant)

[
  "if"
  "else"
  "switch"
  "case"
  "default"
  "for"
  "while"
  "do"
  "return"
  "break"
  "continue"
  "goto"
] @keyword.control

[
  "struct"
  "enum"
  "union"
  "typedef"
  "static"
  "extern"
  "const"
  "volatile"
  "inline"
  "sizeof"
] @keyword
