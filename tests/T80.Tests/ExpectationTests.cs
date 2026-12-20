using T80.Lisp;
using Xunit;

namespace T80.Tests;

public sealed class ExpectationTests
{
    private static Task<Reply> Ask(LispSession image, string form) =>
        image.Ask(new("eval", form)).WaitAsync(TimeSpan.FromSeconds(45));

    private static async Task Check(LispSession image, string body)
    {
        var reply = await Ask(image, $"(progn {body} 1)");
        Assert.Null(reply.Error);
        Assert.Equal("1", reply.Value);
    }

    [Fact]
    public async Task ReorderedRecordsKeepTheirIdentityAndBothOriginalPositions()
    {
        using var image = new LispSession();
        await Check(image, """
            (let* ((report (expect '(("a" "raw ") ("A" "raw") ("z" "gone"))
                                   #(("new" "") ("A" "raw") ("a" "raw") ("next" 4))
                                   :identity #'first
                                   :permit (lambda (id) (member id '("z" "new") :test #'equal))))
                   (rows (getf report :rows)))
              (assert (= 5 (getf report :total)))
              (assert (= 1 (getf report :same)))
              (assert (= 2 (getf report :permitted)))
              (assert (= 2 (getf report :unexpected)))
              (assert (equal (unexpected-changes report) (list (first rows) (fifth rows))))
              (assert (equal (mapcar (lambda (r)
                                       (list (getf r :id) (getf r :before-index) (getf r :after-index)
                                             (getf r :status) (getf r :change)))
                                     rows)
                             '(("a"    1   3   :unexpected :changed)
                               ("A"    2   2   :same       :same)
                               ("z"    3   nil :permitted  :removed)
                               ("new"  nil 1   :permitted  :added)
                               ("next" nil 4   :unexpected :added))))
              (assert (equal (getf (first rows) :before) '("a" "raw ")))
              (assert (equal (getf (first rows) :after) '("a" "raw")))
              (assert (equal (getf (fourth rows) :after) '("new" ""))))
            """);
    }

    [Fact]
    public async Task EmptyInputsAndPresentNilDifferFromMissingRecords()
    {
        using var image = new LispSession();
        await Check(image, """
            (let ((empty (expect nil #())))
              (assert (null (getf empty :rows :missing)))
              (dolist (key '(:total :same :permitted :unexpected))
                (assert (zerop (getf empty key)))))
            (let ((kept (first (getf (expect #(nil) '(nil)) :rows)))
                  (added (first (getf (expect nil '(nil)) :rows)))
                  (removed (first (getf (expect #(nil) nil) :rows))))
              (assert (eq :same (getf kept :status)))
              (assert (eq :added (getf added :change)))
              (assert (eq :removed (getf removed :change)))
              (assert (eq :unexpected (getf removed :status)))
              (assert (eq :unexpected (getf added :status)))
              (assert (= 1 (getf added :after-index) (getf removed :before-index)))
              (assert (null (getf added :before-index)))
              (assert (null (getf removed :after-index)))
              (assert (null (getf added :after :missing)))
              (assert (null (getf removed :before :missing))))
            """);
    }

    [Fact]
    public async Task ComparisonsOnlySeeMatchedValuesAndPermissionsOnlySeeChanges()
    {
        using var image = new LispSession();
        await Check(image, """
            (let ((comparisons 0) (permissions 0))
              (let* ((report
                       (expect '((1 "abc") (2 "old") (3 "gone"))
                               '((2 "new") (1 "ABC") (4 "added"))
                               :identity #'first
                               :otherwise (lambda (before after)
                                            (incf comparisons)
                                            (assert (= (first before) (first after)))
                                            (string-equal (second before) (second after)))
                               :permit (lambda (id)
                                         (incf permissions)
                                         (assert (/= id 1))
                                         (= id 2))))
                     (rows (getf report :rows)))
                (assert (= 2 comparisons))
                (assert (= 3 permissions))
                (assert (equal (mapcar (lambda (row) (getf row :status)) rows)
                               '(:same :permitted :unexpected :unexpected)))
                (assert (equal (getf (first rows) :before) '(1 "abc")))
                (assert (equal (getf (first rows) :after) '(1 "ABC")))))
            """);
    }

    [Fact]
    public async Task DuplicateIdentitiesOnEitherSideAndRuleFailuresSignalAnError()
    {
        using var image = new LispSession();
        foreach (var form in new[]
        {
            "(expect '((1 a) (1 b)) '((1 a)) :identity #'first)",
            "(expect #((1 a)) #((1 a) (1 b)) :identity #'first)",
            "(expect '(nil nil) nil)",
            "(expect '(1) '(1) :otherwise (lambda (a b) (error \"~A ~A\" a b)))",
            "(expect '(1) nil :permit (lambda (id) (error \"~A\" id)))"
        })
            Assert.NotNull((await Ask(image, form)).Error);
        await Check(image, "(assert (= 2 (getf (expect '(2 1) #(1 2)) :same)))");
        Assert.Equal(0, image.Generation);
    }

    [Fact]
    public async Task PropertyPermissionCannotHideASecondChangeOnTheSameRecord()
    {
        using var image = new LispSession();
        await Check(image, """
            (let* ((a '((1 :clock "EXT" :gain 0) (2 :gain 0 :clock "EXT") (3 :label "a")))
                   (b '((3 :label "A") (2 :clock "EXT" :gain 3) (1 :gain 3 :clock "INT")))
                   (checked nil)
                   (report (expect a b :identity #'first :properties #'rest
                                   :otherwise #'equalp
                                   :permit (lambda (id) (error "Unexpected whole-record decision ~S" id))
                                   :permit-property (lambda (id name)
                                                      (push (list id name) checked)
                                                      (eq name :gain))))
                   (outlier (first (unexpected-changes report)))
                   (fields (getf outlier :properties)))
              (assert (equal (expectation-summary report)
                             '(:total 3 :same 1 :permitted 1 :unexpected 1
                               :property-counts (:total 5 :same 2 :permitted 2 :unexpected 1))))
              (assert (equal (reverse checked) '((1 :clock) (1 :gain) (2 :gain))))
              (assert (= 1 (getf outlier :id)))
              (assert (eq :changed (getf outlier :change)))
              (assert (equal (getf outlier :before) (first a)))
              (assert (equal (getf outlier :after) (third b)))
              (assert (equal fields '((:name :clock :change :changed :status :unexpected
                                       :before "EXT" :after "INT")
                                      (:name :gain :change :changed :status :permitted
                                       :before 0 :after 3))))
              (assert (eq :permitted (getf (second (getf report :rows)) :status)))
              (assert (eq :same (getf (third (getf report :rows)) :status))))
            """);
    }

    [Fact]
    public async Task RequiredValuesAreIndependentOfPermissionsAndEquality()
    {
        using var image = new LispSession();
        await Check(image, """
            (let* ((input '(((:target 1) :suffix "old")))
                   (rules '((:value (:target 1) :suffix "Final")))
                   (keys 0) (projections 0))
              (dolist (trial '(("Final" :permitted 0) ("Wrong" :permitted 1)
                               ("old" :same 1) ("final" :permitted 1)))
                (let* ((r (expect input (list (list '(:target 1) :suffix (first trial)))
                                  :identity (lambda (item) (incf keys) (first item))
                                  :properties (lambda (item) (incf projections) (rest item))
                                  :otherwise #'equalp :permit-property (constantly t) :require rules))
                       (summary (expectation-summary r))
                       (failed (failed-postconditions r)))
                  (assert (null (unexpected-changes r)))
                  (assert (= 1 (getf summary (second trial)) (getf summary :required)))
                  (assert (= (third trial) (getf summary :failed) (length failed)))
                  (when failed
                    (assert (equal (first failed)
                                   (list :rule (first rules) :status :failed :presence :present
                                         :actual (first trial) :after-index 1))))))
              (assert (= 8 keys projections)))
            (let ((r (expect '((1 :text "A")) '((1 :text "a"))
                             :identity #'first :properties #'rest :otherwise #'equalp
                             :require '((:value 1 :text "A")))))
              (assert (= 1 (getf r :same) (getf r :failed))))
            """);
    }

    [Fact]
    public async Task PostconditionsDistinguishAbsentRecordsAbsentPropertiesAndPresentNil()
    {
        using var image = new LispSession();
        await Check(image, """
            (let* ((rules '((:present 1 :nil-value) (:value 1 :nil-value nil) (:absent 1 :gone)
                            (:value 1 :gone nil) (:absent 2) (:present 3) (:present 4)
                            (:absent 4 :missing) (:absent 1 :never) (:absent 1 :nil-value)))
                   (r (expect '((1 :gone nil) (2)) '((3) (1 :nil-value nil))
                              :identity #'first :properties #'rest
                              :permit-property (constantly t) :permit-remove (constantly t)
                              :require rules))
                   (checks (getf r :postconditions)))
              (assert (equal rules (mapcar (lambda (c) (getf c :rule)) checks)))
              (assert (equal (mapcar (lambda (c) (list (getf c :status) (getf c :presence)
                                                       (getf c :actual :omitted) (getf c :after-index))) checks)
                             '((:passed :present nil 2) (:passed :present nil 2)
                               (:passed :missing-property nil 2) (:failed :missing-property nil 2)
                               (:passed :missing-record nil nil) (:passed :present (3) 1)
                               (:failed :missing-record nil nil) (:failed :missing-record nil nil)
                               (:passed :missing-property nil 2) (:failed :present nil 2))))
              (assert (= 10 (getf r :required)))
              (assert (= 4 (getf r :failed)))
              (assert (equal (mapcar (lambda (c) (getf c :rule)) (failed-postconditions r))
                             '((:value 1 :gone nil) (:present 4) (:absent 4 :missing) (:absent 1 :nil-value))))
              (assert (equal (mapcar (lambda (row) (getf row :status)) (getf r :rows))
                             '(:permitted :permitted :unexpected))))
            (let ((r (expect nil nil :require '((:present nil) (:absent nil)))))
              (assert (= 1 (getf r :failed)))
              (assert (null (getf r :rows))))
            (let ((r (expect nil '(nil) :require '((:present nil)))))
              (assert (zerop (getf r :failed))))
            """);
    }

    [Fact]
    public async Task RecordPermissionOverridesApplyOnlyInTheirDirectionAndMalformedRulesFail()
    {
        using var image = new LispSession();
        await Check(image, """
            (let ((r (expect '((1 old) (2)) '((1 new) (3)) :identity #'first
                             :permit (lambda (id) (assert (= id 1)) t)
                             :permit-remove (lambda (id) (assert (= id 2)) nil)
                             :permit-add (lambda (id) (assert (= id 3)) t))))
              (assert (equal (mapcar (lambda (row) (getf row :status)) (getf r :rows))
                             '(:permitted :unexpected :permitted)))
              (assert (null (failed-postconditions r))))
            """);
        foreach (var args in new[]
        {
            "42", "'((:absent 1) . bad)", "'((:present . bad))", "'(:present 1)", "'(nil)",
            "'((:bad 1))", "'((:absent))", "'((:present 1 :a :b))", "'((:value 1 :a)) :properties #'rest",
            "'((:value 1 :a nil))", "'((:present 1 :a))", "'((:absent 1 :a))"
        })
            Assert.NotNull((await Ask(image, $"(expect nil nil :require {args})")).Error);
        Assert.Equal(0, image.Generation);
    }

    [Fact]
    public async Task PropertyPresenceAndCoordinatesFollowTheOriginalOrNewIdentity()
    {
        using var image = new LispSession();
        await Check(image, """
            (let* ((permissions nil)
                   (report (expect '((1 nil "A" :gone nil :held nil) (2 9 "B" :v nil) (4 0 nil))
                                   '((3 4 "C" :v nil) (1 8 "B" :held nil :new nil))
                                   :identity #'first :x #'second :y #'third :properties #'cdddr
                                   :permit (lambda (id) (push id permissions) (= id 2))
                                   :permit-property (lambda (id name) (and (= id 1) (eq name :new)))))
                   (rows (getf report :rows))
                   (fields (getf (first rows) :properties)))
              (assert (and (getf report :coordinates) (getf report :property-mode)))
              (assert (equal (reverse permissions) '(2 4 3)))
              (assert (equal (mapcar (lambda (row) (list (getf row :x :absent)
                                                         (getf row :y :absent)
                                                         (getf row :change))) rows)
                             '((nil "A" :changed) (9 "B" :removed) (0 nil :removed) (4 "C" :added))))
              (assert (equal (mapcar (lambda (p) (list (getf p :name) (getf p :change)
                                                       (getf p :status))) fields)
                             '((:gone :removed :unexpected) (:held :same :same) (:new :added :permitted))))
              (assert (eq :permitted (getf (first (getf (second rows) :properties)) :status)))
              (assert (eq :unexpected (getf (third rows) :status)))
              (assert (eq :unexpected (getf (first (getf (fourth rows) :properties)) :status)))
              (assert (equal (getf report :property-counts)
                             '(:total 5 :same 1 :permitted 2 :unexpected 2))))
            (let ((r (expect '((1 nil)) '((1 t)) :identity #'first :x #'first :y #'second)))
              (assert (equal (expectation-summary r) '(:total 1 :same 0 :permitted 0 :unexpected 1)))
              (assert (null (getf (first (getf r :rows)) :y :absent))))
            """);
        foreach (var form in new[]
        {
            "(expect nil nil :permit-property #'equal)",
            "(expect nil nil :x #'first)",
            "(expect nil nil :y #'first)",
            "(expect '((:a nil :a 2)) nil :properties #'identity)",
            "(expect nil '((\"a\" nil \"a\" nil)) :properties #'identity)",
            "(expect '(1) nil :properties #'identity)",
            "(expect '((:key)) nil :properties #'identity)",
            "(expect nil '((:key 1 . bad)) :properties #'identity)"
        })
            Assert.NotNull((await Ask(image, form)).Error);
        await Check(image, "(assert (zerop (getf (getf (expect nil nil :properties #'identity) :property-counts) :total)))");
        Assert.Equal(0, image.Generation);
    }
}
