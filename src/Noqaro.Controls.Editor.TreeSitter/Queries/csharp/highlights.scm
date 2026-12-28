(comment) @comment

[
  (string_literal)
  (verbatim_string_literal)
  (raw_string_literal)
  (interpolated_string_expression)
  (character_literal)
] @string

[
  (integer_literal)
  (real_literal)
] @number

(boolean_literal) @boolean
(null_literal) @constant.builtin

(predefined_type) @type.builtin

(class_declaration name: (identifier) @type)
(struct_declaration name: (identifier) @type)
(record_declaration name: (identifier) @type)
(interface_declaration name: (identifier) @type)
(enum_declaration name: (identifier) @type)
(base_list (identifier) @type)
(generic_name (identifier) @type)
(object_creation_expression type: (identifier) @type)

(method_declaration returns: (identifier) @type)
(method_declaration name: (identifier) @function.method)
(local_function_statement name: (identifier) @function)
(invocation_expression function: (identifier) @function)
(invocation_expression function: (member_access_expression name: (identifier) @function.method))

(parameter type: (identifier) @type)
(parameter name: (identifier) @variable.parameter)
(property_declaration type: (identifier) @type)
(property_declaration name: (identifier) @property)
(variable_declaration type: (identifier) @type)
(attribute name: (identifier) @attribute)

[
  "if"
  "else"
  "switch"
  "case"
  "for"
  "foreach"
  "while"
  "do"
  "return"
  "break"
  "continue"
  "throw"
  "try"
  "catch"
  "finally"
  "yield"
  "await"
] @keyword.control

[
  "using"
  "namespace"
  "class"
  "struct"
  "record"
  "interface"
  "enum"
  "public"
  "private"
  "protected"
  "internal"
  "static"
  "readonly"
  "sealed"
  "abstract"
  "virtual"
  "override"
  "partial"
  "async"
  "unsafe"
  "new"
  "var"
  "in"
  "out"
  "ref"
  "is"
  "as"
  "this"
  "base"
  "true"
  "false"
] @keyword
